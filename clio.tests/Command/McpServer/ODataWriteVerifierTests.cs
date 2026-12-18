using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class ODataWriteVerifierTests {

	private const string Id = "8ecab4a1-0ca3-4515-9399-efe0a19390bd";
	private const string Product = "4c7a6ead-4eb8-4fc0-863e-98a664569fed";
	private const string Contact = "16be3651-8fe2-4159-8dd0-a803d4683dd3";
	private const string KeyUrl = "http://creatio/odata/ForecastSheet(" + Id + ")";

	private IApplicationClient _client = null!;
	private IServiceUrlBuilder _urlBuilder = null!;
	private ODataWriteVerifier _verifier = null!;

	[SetUp]
	public void SetUp() {
		_client = Substitute.For<IApplicationClient>();
		_urlBuilder = Substitute.For<IServiceUrlBuilder>();
		_urlBuilder.Build(Arg.Any<string>()).Returns(call => $"http://creatio/{call.Arg<string>()}");
		_verifier = new ODataWriteVerifier();
	}

	private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

	private static string NewGuid() => Guid.NewGuid().ToString();

	private const string NodeLimitError =
		"{\"error\":{\"code\":\"\",\"message\":\"The query specified in the URI is not valid. The node count limit of '100' has been exceeded. To increase the limit, set the 'MaxNodeCount' property on EnableQueryAttribute or ODataValidationSettings.\"}}";

	/// <summary>The collection answer holding every record whose Id the read-back URL filters on, stored as sent.</summary>
	private static string StoredRows(IEnumerable<ODataSentRecord> records, string url) =>
		"{\"value\":[" + string.Join(",", records
			.Where(record => url.Contains(record.Id, StringComparison.Ordinal))
			.Select(record => $"{{\"Id\":\"{record.Id}\",\"Name\":\"x\"}}")) + "]}";

	[Test]
	[Description("A field the entity rule replaced is reported with the sent and the stored value (the ForecastSheet case of clio#1995).")]
	public void VerifyRecord_Should_Report_A_Field_Stored_With_Another_Value() {
		// Arrange
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($"{{\"Id\":\"{Id}\",\"ForecastEntityId\":\"{Contact}\",\"Name\":\"Q1\"}}");

		// Act
		ODataWriteVerification result = _verifier.VerifyRecord(_client, _urlBuilder, "ForecastSheet", Id,
			Json($"{{\"ForecastEntityId\":\"{Product}\",\"Name\":\"Q1\"}}"), null);

		// Assert
		result.Verified.Should().BeTrue(because: "the read-back returned the record");
		result.Diverged.Should().ContainSingle(because: "only ForecastEntityId was stored differently");
		result.Diverged[0].Field.Should().Be("ForecastEntityId", because: "the divergence names the field as sent");
		result.Diverged[0].Sent.GetString().Should().Be(Product, because: "the divergence carries the sent value");
		result.Diverged[0].Stored.GetString().Should().Be(Contact, because: "the divergence carries the stored value");
		result.DivergenceWarning.Should().Contain("ForecastEntityId",
			because: "the warning names the field the caller must look at");
		_client.Received(1).ExecuteGetRequest(KeyUrl + "?$select=ForecastEntityId%2CName",
			ODataWriteVerifier.ReadBackTimeoutMs, 1);
	}

	/// <summary>A RuntimeEntitySchemaRequest answer declaring one column of <paramref name="dataValueType"/>.</summary>
	private static string SchemaWithColumn(string column, int dataValueType) =>
		"{\"success\":true,\"schema\":{\"uId\":\"" + Guid.NewGuid() + "\",\"name\":\"Contact\",\"columns\":{\"items\":{"
		+ "\"" + Guid.NewGuid() + "\":{\"uId\":\"" + Guid.NewGuid() + "\",\"name\":\"" + column + "\",\"dataValueType\":"
		+ dataValueType + "}}}}}";

	private void StoreBirthDateAtUtcMidnight(string schemaAnswer) {
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($"{{\"Id\":\"{Id}\",\"Name\":\"Q1\",\"BirthDate\":\"2026-07-14T00:00:00Z\"}}");
		_client.ExecutePostRequest(Arg.Any<string>(), Arg.Is<string>(body => body.Contains("\"Name\":\"Contact\"")),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>()).Returns(schemaAnswer);
	}

	private static readonly IReadOnlyDictionary<string, string> DateTimeOffsetTypes =
		new Dictionary<string, string> { ["BirthDate"] = "Edm.DateTimeOffset", ["Name"] = "Edm.String" };

	[Test]
	[Description("A DateTime column (data value type 7) whose sent time was reset to UTC midnight is a divergence: the entity schema tells it from a Date column, which $metadata types alike (ENG-107611).")]
	public void VerifyRecord_Should_Report_A_DateTime_Reset_To_Midnight_As_Diverged() {
		// Arrange
		StoreBirthDateAtUtcMidnight(SchemaWithColumn("BirthDate", 7));

		// Act
		ODataWriteVerification result = _verifier.VerifyRecord(_client, _urlBuilder, "Contact", Id,
			Json("{\"Name\":\"Q1\",\"BirthDate\":\"2026-07-14T15:30:00Z\"}"), DateTimeOffsetTypes);

		// Assert
		result.Diverged.Should().ContainSingle(because: "a DateTime column keeps the instant, and the stored one is another")
			.Which.Field.Should().Be("BirthDate", because: "the divergence names the reset field");
		result.Note.Should().BeNull(because: "the schema decided the match, so nothing was left unconfirmed");
		_client.Received(1).ExecutePostRequest(Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("\"Name\":\"Contact\"")), ODataWriteVerifier.ReadBackTimeoutMs, 1, 1);
	}

	[Test]
	[Description("A Date column (data value type 8) keeps only the calendar date, so the sent date stored as UTC midnight is the same value and the field counts as compared.")]
	public void VerifyRecord_Should_Accept_The_Calendar_Date_Of_A_Date_Column() {
		// Arrange
		StoreBirthDateAtUtcMidnight(SchemaWithColumn("BirthDate", 8));

		// Act
		ODataWriteVerification result = _verifier.VerifyRecord(_client, _urlBuilder, "Contact", Id,
			Json("{\"BirthDate\":\"2026-07-14T15:30:00+03:00\"}"), DateTimeOffsetTypes);

		// Assert
		result.Verified.Should().BeTrue(because: "the Date column's calendar date was compared and matched");
		result.Diverged.Should().BeEmpty(because: "a Date column dropping the time is not a changed value");
		result.Note.Should().BeNull(because: "nothing was left unconfirmed");
	}

	[Test]
	[Description("When the entity schema cannot be read, a stored UTC midnight of the sent date stays unconfirmed with a note: never a false divergence, never counted as compared.")]
	public void VerifyRecord_Should_Leave_The_Midnight_Match_Unconfirmed_When_The_Schema_Is_Not_Read() {
		// Arrange
		StoreBirthDateAtUtcMidnight("{\"success\":false,\"errorInfo\":{\"message\":\"denied\"}}");

		// Act
		ODataWriteVerification result = _verifier.VerifyRecord(_client, _urlBuilder, "Contact", Id,
			Json("{\"BirthDate\":\"2026-07-14T15:30:00Z\"}"), DateTimeOffsetTypes);

		// Assert
		result.Verified.Should().BeFalse(because: "the only sent field could not be confirmed");
		result.Diverged.Should().BeEmpty(because: "without the column kind the comparer cannot claim a divergence");
		result.Note.Should().Contain("BirthDate", because: "the note names the field that was not compared");
	}

	[Test]
	[Description("The entity schema is read only when a date match needs it: a write whose values match literally sends no RuntimeEntitySchemaRequest.")]
	public void VerifyRecord_Should_Not_Read_The_Schema_When_No_Date_Match_Needs_It() {
		// Arrange
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($"{{\"Id\":\"{Id}\",\"BirthDate\":\"2026-07-14T15:30:00Z\"}}");

		// Act
		ODataWriteVerification result = _verifier.VerifyRecord(_client, _urlBuilder, "Contact", Id,
			Json("{\"BirthDate\":\"2026-07-14T15:30:00Z\"}"), DateTimeOffsetTypes);

		// Assert
		result.Verified.Should().BeTrue(because: "the value was stored as sent");
		_client.DidNotReceiveWithAnyArgs().ExecutePostRequest(null!, null!, 0, 0, 0);
	}

	[Test]
	[Description("A Date column whose sent value names another calendar date than the stored one is a divergence even when the two are the same instant: 19:00-05:00 sent and the next day's UTC midnight stored moved the date by a day.")]
	public void VerifyRecord_Should_Report_A_Date_Moved_To_Another_Day_On_A_Date_Column() {
		// Arrange
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($"{{\"Id\":\"{Id}\",\"BirthDate\":\"2026-07-15T00:00:00Z\"}}");
		_client.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(SchemaWithColumn("BirthDate", 8));

		// Act
		ODataWriteVerification result = _verifier.VerifyRecord(_client, _urlBuilder, "Contact", Id,
			Json("{\"BirthDate\":\"2026-07-14T19:00:00-05:00\"}"), DateTimeOffsetTypes);

		// Assert
		result.Diverged.Should().ContainSingle(because: "a Date column keeps the calendar date, and the stored one is the next day")
			.Which.Field.Should().Be("BirthDate", because: "the divergence names the moved field");
	}

	[Test]
	[Description("A schema read that outlasts the batch deadline is abandoned like a chunk read: its rows' date matches stay unconfirmed, and no later chunk is sent on the client it still holds.")]
	public void VerifyRecords_Should_Stop_After_A_Schema_Read_Outlasts_The_Deadline() {
		// Arrange
		List<ODataSentRecord> records = Enumerable.Range(0, 17)
			.Select(_ => new ODataSentRecord(NewGuid(), Json("{\"BirthDate\":\"2026-07-14T15:30:00Z\"}")))
			.ToList();
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(call => "{\"value\":[" + string.Join(",", records
				.Where(record => call.ArgAt<string>(0).Contains(record.Id, StringComparison.Ordinal))
				.Select(record => $"{{\"Id\":\"{record.Id}\",\"BirthDate\":\"2026-07-14T00:00:00Z\"}}")) + "]}");
		using System.Threading.ManualResetEventSlim release = new(false);
		_client.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(_ => {
				release.Wait(TimeSpan.FromSeconds(30));
				return SchemaWithColumn("BirthDate", 7);
			});

		// Act - the budget allows one short read, so the blocked schema read is abandoned at its deadline
		IReadOnlyDictionary<string, ODataWriteVerification> outcomes = _verifier.VerifyRecords(_client, _urlBuilder,
			"Contact", records, DateTimeOffsetTypes, () => ODataWriteVerifier.MinReadBudgetMs + 200);
		release.Set();

		// Assert
		_client.ReceivedWithAnyArgs(1).ExecuteGetRequest(null!, 0, 0, 0);
		outcomes.Should().HaveCount(records.Count, because: "every row gets an outcome");
		outcomes.Values.Should().OnlyContain(outcome => !outcome.Verified && outcome.Diverged.Count == 0,
			because: "the first chunk's dates stayed unconfirmed and the second chunk was not read");
		outcomes.Values.Count(outcome => outcome.Note!.Contains("earlier read-back")).Should().Be(1,
			because: "the row of the second chunk names the abandoned read as the reason");
	}

	[Test]
	[Description("A batch reads the entity schema once, however many rows need the column kind, and reports each DateTime reset as a divergence.")]
	public void VerifyRecords_Should_Read_The_Schema_Once_Per_Batch() {
		// Arrange
		List<ODataSentRecord> records = Enumerable.Range(0, 3)
			.Select(_ => new ODataSentRecord(NewGuid(), Json("{\"BirthDate\":\"2026-07-14T15:30:00Z\"}")))
			.ToList();
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"value\":[" + string.Join(",", records.Select(record =>
				$"{{\"Id\":\"{record.Id}\",\"BirthDate\":\"2026-07-14T00:00:00Z\"}}")) + "]}");
		_client.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(SchemaWithColumn("BirthDate", 7));

		// Act
		IReadOnlyDictionary<string, ODataWriteVerification> outcomes = _verifier.VerifyRecords(_client, _urlBuilder,
			"Contact", records, DateTimeOffsetTypes, () => 60_000);

		// Assert
		outcomes.Values.Should().OnlyContain(outcome => outcome.Diverged.Count == 1,
			because: "every row's DateTime was reset to midnight");
		_client.ReceivedWithAnyArgs(1).ExecutePostRequest(null!, null!, 0, 0, 0);
	}

	[Test]
	[Description("A record stored exactly as sent, up to GUID case and a time-zone form, is verified with no divergence.")]
	public void VerifyRecord_Should_Report_No_Divergence_When_The_Values_Match() {
		// Arrange
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($"{{\"Id\":\"{Id}\",\"OwnerId\":\"{Product.ToUpperInvariant()}\",\"DueDate\":\"2024-01-01T02:00:00Z\"}}");

		// Act
		ODataWriteVerification result = _verifier.VerifyRecord(_client, _urlBuilder, "ForecastSheet", Id,
			Json($"{{\"OwnerId\":\"{Product}\",\"DueDate\":\"2024-01-01T04:00:00+02:00\"}}"),
			new Dictionary<string, string> { ["OwnerId"] = "Edm.Guid", ["DueDate"] = "Edm.DateTimeOffset" });

		// Assert
		result.Verified.Should().BeTrue(because: "the read-back returned the record");
		result.Diverged.Should().BeEmpty(because: "both values are the sent values in another form");
		result.DivergenceWarning.Should().BeNull(because: "there is nothing to warn about");
	}

	[TestCase("{\"error\":{\"code\":\"\",\"message\":\"No access\"}}")]
	[TestCase("")]
	[TestCase("<html><head><title>500</title></head></html>")]
	[Description("A read-back that answers with an error, nothing or a non-JSON page leaves the write unverified with a reason, and echoes no server text.")]
	public void VerifyRecord_Should_Be_Unverified_When_The_Read_Back_Fails(string body) {
		// Arrange
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>()).Returns(body);

		// Act
		ODataWriteVerification result = _verifier.VerifyRecord(_client, _urlBuilder, "ForecastSheet", Id,
			Json("{\"Name\":\"Q1\"}"), null);

		// Assert
		result.Verified.Should().BeFalse(because: "no stored value was read");
		result.Note.Should().Contain("not compared", because: "the caller is told why the write was not verified");
		result.Note.Should().NotContain("No access", because: "server-authored prose is not echoed into the transcript");
	}

	[Test]
	[Description("A transport exception from the read-back is reported as unverified, never thrown into the write's response.")]
	public void VerifyRecord_Should_Be_Unverified_When_The_Read_Back_Throws() {
		// Arrange
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Throws(new InvalidOperationException("connection reset"));

		// Act
		ODataWriteVerification result = _verifier.VerifyRecord(_client, _urlBuilder, "ForecastSheet", Id,
			Json("{\"Name\":\"Q1\"}"), null);

		// Assert
		result.Verified.Should().BeFalse(because: "the read-back did not complete");
		result.Note.Should().Contain("connection reset", because: "the transport reason is kept, redacted");
	}

	[Test]
	[Description("When every sent field is one a read-back cannot compare (a binary column, an @odata.bind lookup), no GET is made and the write is NOT reported as verified: the note names the fields.")]
	public void VerifyRecord_Should_Not_Claim_Verified_When_No_Sent_Field_Can_Be_Compared() {
		// Act
		ODataWriteVerification result = _verifier.VerifyRecord(_client, _urlBuilder, "SysImage", Id,
			Json("{\"Data\":\"iVBORw0KGgo=\",\"Owner@odata.bind\":\"Contact(" + Contact + ")\"}"),
			new Dictionary<string, string> { ["Data"] = "Edm.Stream" });

		// Assert
		result.Verified.Should().BeFalse(because: "a lookup set through @odata.bind can be replaced by a rule, and nothing was checked");
		result.Note.Should().Contain("'Data'", because: "the caller is told which fields were not compared")
			.And.Contain("'Owner@odata.bind'", because: "a skipped lookup binding is named too");
		_client.DidNotReceiveWithAnyArgs().ExecuteGetRequest(null!, 0, 0, 0);
	}

	[Test]
	[Description("A sent field that cannot be compared is named in the note even when the other fields were read back and compared.")]
	public void VerifyRecord_Should_Name_Skipped_Fields_Next_To_Compared_Ones() {
		// Arrange
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($"{{\"Id\":\"{Id}\",\"Name\":\"Q1\"}}");

		// Act
		ODataWriteVerification result = _verifier.VerifyRecord(_client, _urlBuilder, "ForecastSheet", Id,
			Json("{\"Name\":\"Q1\",\"Owner@odata.bind\":\"Contact(" + Contact + ")\"}"), null);

		// Assert
		result.Verified.Should().BeTrue(because: "Name was read back and compared");
		result.Note.Should().Contain("'Owner@odata.bind' was not compared",
			because: "verified=true must not hide a sent lookup that was never checked");
		_client.Received(1).ExecuteGetRequest(KeyUrl + "?$select=Name", ODataWriteVerifier.ReadBackTimeoutMs, 1);
	}

	[Test]
	[Description("A sent field the read-back does not return is named in the note and not reported as a divergence.")]
	public void VerifyRecord_Should_Name_A_Field_The_Read_Back_Did_Not_Return() {
		// Arrange
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($"{{\"Id\":\"{Id}\",\"Name\":\"Q1\"}}");

		// Act
		ODataWriteVerification result = _verifier.VerifyRecord(_client, _urlBuilder, "ForecastSheet", Id,
			Json("{\"Name\":\"Q1\",\"Notes\":\"x\"}"), null);

		// Assert
		result.Verified.Should().BeTrue(because: "the record was read");
		result.Diverged.Should().BeEmpty(because: "a missing field is not evidence of another stored value");
		result.Note.Should().Contain("'Notes'", because: "the caller is told which field was not compared");
	}

	[Test]
	[Description("Created rows are read back by Id with one batched GET, and each row gets its own outcome.")]
	public void VerifyRecords_Should_Read_A_Batch_With_One_Get_And_Compare_Each_Row() {
		// Arrange
		string first = NewGuid();
		string second = NewGuid();
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($"{{\"value\":[{{\"Id\":\"{first}\",\"Path\":\"Contact\"}},{{\"Id\":\"{second.ToUpperInvariant()}\",\"Path\":\"Product\"}}]}}");
		List<ODataSentRecord> records = [
			new(first, Json("{\"Path\":\"Product\"}")),
			new(second, Json("{\"Path\":\"Product\"}"))
		];

		// Act
		IReadOnlyDictionary<string, ODataWriteVerification> outcomes = _verifier.VerifyRecords(_client, _urlBuilder,
			"ForecastColumn", records, null, () => 60_000);

		// Assert
		outcomes[first].Diverged.Should().ContainSingle(because: "the first row was stored as Contact");
		outcomes[second].Verified.Should().BeTrue(because: "the second row was returned, in another Id letter case");
		outcomes[second].Diverged.Should().BeEmpty(because: "the second row was stored as sent");
		_client.Received(1).ExecuteGetRequest(
			Arg.Is<string>(url => url.StartsWith("http://creatio/odata/ForecastColumn?$filter=", StringComparison.Ordinal)
				&& url.Contains(first, StringComparison.Ordinal) && url.Contains(second, StringComparison.Ordinal)
				&& url.EndsWith("&$select=Id%2CPath", StringComparison.Ordinal)),
			Arg.Any<int>(), 1);
	}

	[Test]
	[Description("A large batch whose $select is as wide as a chunk keeps is split so that no read-back query passes the IIS query-string limit: 16 Ids and the widest kept $select still fit it.")]
	public void VerifyRecords_Should_Split_Ids_Into_Queries_Under_The_Length_Limit() {
		// Arrange - 74 fields of 9 characters make a $select of 890 escaped characters, just under the width a
		// chunk keeps, so every query carries both its widest $select and a full chunk of Ids
		string sent = "{" + string.Join(",", Enumerable.Range(0, 74).Select(index => $"\"Column{index:000}\":\"x\"")) + "}";
		List<ODataSentRecord> records = Enumerable.Range(0, 100)
			.Select(_ => new ODataSentRecord(NewGuid(), Json(sent)))
			.ToList();
		List<string> urls = [];
		_client.ExecuteGetRequest(Arg.Do<string>(urls.Add), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"value\":[]}");

		// Act
		_verifier.VerifyRecords(_client, _urlBuilder, "Account", records, null, () => 60_000);

		// Assert
		urls.Count.Should().BeGreaterThan(1, because: "100 ids do not fit one query");
		urls.Should().OnlyContain(url => url.Contains("&$select=", StringComparison.Ordinal),
			because: "the $select is narrow enough to keep, so the length check runs with it");
		urls.Select(url => url[(url.IndexOf('?') + 1)..].Length).Should()
			.OnlyContain(length => length <= ODataWriteVerifier.MaxQueryLength,
				because: "IIS refuses a query string over its limit");
		records.Should().OnlyContain(record => urls.Any(url => url.Contains(record.Id, StringComparison.Ordinal)),
			because: "every created row is read back");
	}

	[Test]
	[Description("Creatio refuses a $filter of more than 16 Id terms (OData node count limit), so 17 created rows are read back with two queries of at most 16 Ids, and every row is checked (ENG-107611).")]
	public void VerifyRecords_Should_Put_At_Most_16_Ids_In_One_Query() {
		// Arrange
		List<ODataSentRecord> records = Enumerable.Range(0, 17)
			.Select(_ => new ODataSentRecord(NewGuid(), Json("{\"Name\":\"x\"}")))
			.ToList();
		List<string> urls = [];
		_client.ExecuteGetRequest(Arg.Do<string>(urls.Add), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(call => StoredRows(records, call.ArgAt<string>(0)));

		// Act
		IReadOnlyDictionary<string, ODataWriteVerification> outcomes = _verifier.VerifyRecords(_client, _urlBuilder,
			"Contact", records, null, () => 60_000);

		// Assert
		urls.Should().HaveCount(2, because: "17 Ids are one more than a query may carry");
		urls.Select(url => records.Count(record => url.Contains(record.Id, StringComparison.Ordinal))).Should()
			.OnlyContain(ids => ids <= ODataWriteVerifier.MaxIdsPerChunk,
				because: "a query over 16 Id terms is refused by Creatio");
		outcomes.Values.Should().OnlyContain(outcome => outcome.Verified,
			because: "every created row was read back and compared");
	}

	[Test]
	[Description("A chunk Creatio refuses over its node count limit is split in two and read again, so a server with a lower limit still has every row checked.")]
	public void VerifyRecords_Should_Split_A_Chunk_Refused_Over_The_Node_Count_Limit() {
		// Arrange
		List<ODataSentRecord> records = Enumerable.Range(0, 16)
			.Select(_ => new ODataSentRecord(NewGuid(), Json("{\"Name\":\"x\"}")))
			.ToList();
		List<string> urls = [];
		_client.ExecuteGetRequest(Arg.Do<string>(urls.Add), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(call => records.Count(record => call.ArgAt<string>(0).Contains(record.Id, StringComparison.Ordinal)) > 8
				? NodeLimitError
				: StoredRows(records, call.ArgAt<string>(0)));

		// Act
		IReadOnlyDictionary<string, ODataWriteVerification> outcomes = _verifier.VerifyRecords(_client, _urlBuilder,
			"Contact", records, null, () => 60_000);

		// Assert
		urls.Should().HaveCount(3, because: "the refused chunk of 16 is read again as two chunks of 8");
		outcomes.Values.Should().OnlyContain(outcome => outcome.Verified,
			because: "both halves were read back and compared");
	}

	[Test]
	[Description("The size a refused chunk was split to caps every chunk read after it, so 32 rows on a server that accepts 8 Ids take one refused read and four reads of 8, not a refused read for each 16-Id chunk.")]
	public void VerifyRecords_Should_Cap_Later_Chunks_At_The_Size_That_Was_Accepted() {
		// Arrange
		List<ODataSentRecord> records = Enumerable.Range(0, 32)
			.Select(_ => new ODataSentRecord(NewGuid(), Json("{\"Name\":\"x\"}")))
			.ToList();
		List<string> urls = [];
		_client.ExecuteGetRequest(Arg.Do<string>(urls.Add), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(call => records.Count(record => call.ArgAt<string>(0).Contains(record.Id, StringComparison.Ordinal)) > 8
				? NodeLimitError
				: StoredRows(records, call.ArgAt<string>(0)));

		// Act
		IReadOnlyDictionary<string, ODataWriteVerification> outcomes = _verifier.VerifyRecords(_client, _urlBuilder,
			"Contact", records, null, () => 60_000);

		// Assert
		urls.Should().HaveCount(5, because: "only the first 16-Id chunk is refused; the second is read at the accepted size");
		outcomes.Values.Should().OnlyContain(outcome => outcome.Verified,
			because: "every row was read back and compared");
	}

	[Test]
	[Description("A chunk Creatio refuses at every size is halved until one Id is refused; then no further query is sent (4 rows: reads of 4, 2 and 1 Ids), and every row is unverified with the too-complex note.")]
	public void VerifyRecords_Should_Stop_Splitting_When_Every_Size_Is_Refused() {
		// Arrange
		List<ODataSentRecord> records = Enumerable.Range(0, 4)
			.Select(_ => new ODataSentRecord(NewGuid(), Json("{\"Name\":\"x\"}")))
			.ToList();
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(NodeLimitError);

		// Act
		IReadOnlyDictionary<string, ODataWriteVerification> outcomes = _verifier.VerifyRecords(_client, _urlBuilder,
			"Contact", records, null, () => 60_000);

		// Assert
		_client.ReceivedWithAnyArgs(3).ExecuteGetRequest(null!, 0, 0, 0);
		outcomes.Should().HaveCount(records.Count, because: "every row gets an outcome");
		outcomes.Values.Should().OnlyContain(outcome => !outcome.Verified && outcome.Note!.Contains("too complex"),
			because: "no size was accepted, and the note names the refused query");
	}

	[Test]
	[Description("When the budget runs out while halves of a refused chunk are still queued, the queued halves are not read and their rows are unverified with the budget as the reason.")]
	public void VerifyRecords_Should_Give_Queued_Halves_The_Budget_Note_When_The_Budget_Runs_Out() {
		// Arrange
		List<ODataSentRecord> records = Enumerable.Range(0, 16)
			.Select(_ => new ODataSentRecord(NewGuid(), Json("{\"Name\":\"x\"}")))
			.ToList();
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(NodeLimitError);
		int budgetCalls = 0;

		// Act - the first read sees a full budget, every later one sees it spent
		IReadOnlyDictionary<string, ODataWriteVerification> outcomes = _verifier.VerifyRecords(_client, _urlBuilder,
			"Contact", records, null, () => budgetCalls++ == 0 ? 60_000 : ODataWriteVerifier.MinReadBudgetMs - 1);

		// Assert
		_client.ReceivedWithAnyArgs(1).ExecuteGetRequest(null!, 0, 0, 0);
		outcomes.Should().HaveCount(records.Count, because: "the queued halves still give every row an outcome");
		outcomes.Values.Should().OnlyContain(outcome => !outcome.Verified && outcome.Note!.Contains("budget"),
			because: "the halves were queued but never read, so the reason is the spent budget");
	}

	[Test]
	[Description("A single record Creatio still refuses over its node count limit is unverified with a note that names the refused query, not access rights.")]
	public void VerifyRecords_Should_Name_The_Refused_Query_When_Even_One_Id_Is_Refused() {
		// Arrange
		string id = NewGuid();
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(NodeLimitError);

		// Act
		IReadOnlyDictionary<string, ODataWriteVerification> outcomes = _verifier.VerifyRecords(_client, _urlBuilder,
			"Contact", [new ODataSentRecord(id, Json("{\"Name\":\"x\"}"))], null, () => 60_000);

		// Assert
		outcomes[id].Verified.Should().BeFalse(because: "the stored values were not read");
		outcomes[id].Note.Should().Contain("too complex", because: "the note names why Creatio refused the query")
			.And.NotContain("access rights", because: "access rights did not cause it");
		_client.ReceivedWithAnyArgs(1).ExecuteGetRequest(null!, 0, 0, 0);
	}

	[Test]
	[Description("A read-back Creatio answers with any other error is unverified with a note that does not guess access rights as the cause.")]
	public void VerifyRecords_Should_Not_Blame_Access_Rights_For_A_Refused_Query() {
		// Arrange
		string id = NewGuid();
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"error\":{\"code\":\"\",\"message\":\"Something else\"}}");

		// Act
		IReadOnlyDictionary<string, ODataWriteVerification> outcomes = _verifier.VerifyRecords(_client, _urlBuilder,
			"Contact", [new ODataSentRecord(id, Json("{\"Name\":\"x\"}"))], null, () => 60_000);

		// Assert
		outcomes[id].Verified.Should().BeFalse(because: "the stored values were not read");
		outcomes[id].Note.Should().Contain("error", because: "the note says Creatio answered with an error")
			.And.NotContain("access rights", because: "the cause of an error answer is not known");
		_client.ReceivedWithAnyArgs(1).ExecuteGetRequest(null!, 0, 0, 0);
	}

	[Test]
	[Description("When the batch budget is spent, the rows are left unverified and no read-back is sent.")]
	public void VerifyRecords_Should_Not_Read_When_The_Budget_Is_Spent() {
		// Arrange
		string id = NewGuid();

		// Act
		IReadOnlyDictionary<string, ODataWriteVerification> outcomes = _verifier.VerifyRecords(_client, _urlBuilder,
			"Account", [new ODataSentRecord(id, Json("{\"Name\":\"x\"}"))], null,
			() => ODataWriteVerifier.MinReadBudgetMs - 1);

		// Assert
		outcomes[id].Verified.Should().BeFalse(because: "there was no time left to read the row");
		outcomes[id].Note.Should().Contain("budget", because: "the caller is told why");
		_client.DidNotReceiveWithAnyArgs().ExecuteGetRequest(null!, 0, 0, 0);
	}

	[Test]
	[Description("A created row the read-back does not return (for example hidden by access rights) is unverified, not diverged.")]
	public void VerifyRecords_Should_Leave_A_Row_The_Read_Back_Did_Not_Return_Unverified() {
		// Arrange
		string id = NewGuid();
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"value\":[]}");

		// Act
		IReadOnlyDictionary<string, ODataWriteVerification> outcomes = _verifier.VerifyRecords(_client, _urlBuilder,
			"Account", [new ODataSentRecord(id, Json("{\"Name\":\"x\"}"))], null, () => 60_000);

		// Assert
		outcomes[id].Verified.Should().BeFalse(because: "the stored row was not seen");
		outcomes[id].Diverged.Should().BeEmpty(because: "an unseen row is not evidence of another stored value");
	}
	[Test]
	[Description("A created record whose Id is not a GUID is unverified with that reason, and no read-back is sent for it.")]
	public void VerifyRecords_Should_Name_A_Missing_Record_Id_As_The_Reason() {
		// Act
		IReadOnlyDictionary<string, ODataWriteVerification> outcomes = _verifier.VerifyRecords(_client, _urlBuilder,
			"Account", [new ODataSentRecord("not-a-guid", Json("{\"Name\":\"x\"}"))], null, () => 60_000);

		// Assert
		outcomes["not-a-guid"].Verified.Should().BeFalse(because: "a record without a GUID Id cannot be addressed");
		outcomes["not-a-guid"].Note.Should().Contain("Id", because: "the reason is the missing Id, not a failed read")
			.And.NotContain("usable answer", because: "no read-back was sent, so none failed");
		_client.DidNotReceiveWithAnyArgs().ExecuteGetRequest(null!, 0, 0, 0);
	}

	[Test]
	[Description("A cancelled call reads no further chunk; its rows are unverified with the cancellation as the reason.")]
	public void VerifyRecords_Should_Not_Read_After_Cancellation() {
		// Arrange
		string id = NewGuid();
		using System.Threading.CancellationTokenSource cancellation = new();
		cancellation.Cancel();

		// Act
		IReadOnlyDictionary<string, ODataWriteVerification> outcomes = _verifier.VerifyRecords(_client, _urlBuilder,
			"Account", [new ODataSentRecord(id, Json("{\"Name\":\"x\"}"))], null, () => 60_000, cancellation.Token);

		// Assert
		outcomes[id].Verified.Should().BeFalse(because: "the caller is gone, so nothing is read");
		outcomes[id].Note.Should().Contain("cancelled", because: "the reason is the cancellation");
		_client.DidNotReceiveWithAnyArgs().ExecuteGetRequest(null!, 0, 0, 0);
	}

	[Test]
	[Description("When the budget runs out between chunks, the chunks already read keep their outcome and only the rest are unverified.")]
	public void VerifyRecords_Should_Read_Chunks_Until_The_Budget_Runs_Out() {
		// Arrange
		List<ODataSentRecord> records = Enumerable.Range(0, 100)
			.Select(_ => new ODataSentRecord(NewGuid(), Json("{\"Name\":\"x\"}")))
			.ToList();
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(call => "{\"value\":[" + string.Join(",", records
				.Where(record => call.ArgAt<string>(0).Contains(record.Id, StringComparison.Ordinal))
				.Select(record => $"{{\"Id\":\"{record.Id}\",\"Name\":\"x\"}}")) + "]}");
		int budgetCalls = 0;

		// Act - the first chunk sees a full budget, every later one sees it spent
		IReadOnlyDictionary<string, ODataWriteVerification> outcomes = _verifier.VerifyRecords(_client, _urlBuilder,
			"Account", records, null, () => budgetCalls++ == 0 ? 60_000 : ODataWriteVerifier.MinReadBudgetMs - 1);

		// Assert
		_client.ReceivedWithAnyArgs(1).ExecuteGetRequest(null!, 0, 0, 0);
		outcomes.Values.Should().Contain(outcome => outcome.Verified,
			because: "the rows of the first chunk were read before the budget ran out");
		outcomes.Values.Should().Contain(outcome => !outcome.Verified && outcome.Note!.Contains("budget"),
			because: "the rows after it were not read and say why");
		outcomes.Should().HaveCount(records.Count, because: "every row gets an outcome");
	}

	[Test]
	[Description("When the union of sent field names is too long for $select, the chunk reads every column instead, and still compares the sent fields.")]
	public void VerifyRecords_Should_Drop_Select_When_The_Field_List_Is_Too_Long() {
		// Arrange
		string id = NewGuid();
		string fields = string.Join(",", Enumerable.Range(0, 60).Select(index => $"\"LongColumnName{index:D3}\":\"v\""));
		string url = null!;
		_client.ExecuteGetRequest(Arg.Do<string>(value => url = value), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($"{{\"value\":[{{\"Id\":\"{id}\",\"LongColumnName000\":\"other\"}}]}}");

		// Act
		IReadOnlyDictionary<string, ODataWriteVerification> outcomes = _verifier.VerifyRecords(_client, _urlBuilder,
			"Account", [new ODataSentRecord(id, Json("{" + fields + "}"))], null, () => 60_000);

		// Assert
		url.Should().NotContain("$select=", because: "a $select this long would crowd the Ids out of the query");
		url[(url.IndexOf('?') + 1)..].Length.Should().BeLessThanOrEqualTo(ODataWriteVerifier.MaxQueryLength,
			because: "the query still fits the IIS limit");
		outcomes[id].Diverged.Should().ContainSingle(divergence => divergence.Field == "LongColumnName000",
			because: "the sent fields are still compared against the full record");
	}

	[Test]
	[Description("A record read back without any of the sent fields compared nothing, so the write is not reported as verified.")]
	public void VerifyRecord_Should_Not_Claim_Verified_When_The_Read_Back_Returned_No_Sent_Field() {
		// Arrange
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($"{{\"Id\":\"{Id}\"}}");

		// Act
		ODataWriteVerification result = _verifier.VerifyRecord(_client, _urlBuilder, "ForecastSheet", Id,
			Json("{\"Name\":\"Q1\"}"), null);

		// Assert
		result.Verified.Should().BeFalse(because: "no sent field was compared, so nothing was verified");
		result.Diverged.Should().BeEmpty(because: "a missing field is not evidence of another stored value");
		result.Note.Should().Contain("'Name'", because: "the caller is told which field was not compared");
	}

	[Test]
	[Description("A created row read back without any of its sent fields is not reported as verified.")]
	public void VerifyRecords_Should_Not_Claim_Verified_When_The_Row_Has_No_Sent_Field() {
		// Arrange
		string id = NewGuid();
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($"{{\"value\":[{{\"Id\":\"{id}\"}}]}}");

		// Act
		IReadOnlyDictionary<string, ODataWriteVerification> outcomes = _verifier.VerifyRecords(_client, _urlBuilder,
			"Account", [new ODataSentRecord(id, Json("{\"Name\":\"x\"}"))], null, () => 60_000);

		// Assert
		outcomes[id].Verified.Should().BeFalse(because: "the row came back, but none of its sent fields did");
		outcomes[id].Note.Should().Contain("'Name'", because: "the caller is told which field was not compared");
	}

	[Test]
	[Description("A date-only value whose match depends on the server's time zone is not counted as compared, so a write of only that field is not verified.")]
	public void VerifyRecord_Should_Not_Count_A_Date_Only_Match_The_Server_Zone_Decides() {
		// Arrange
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($"{{\"Id\":\"{Id}\",\"DueDate\":\"2024-01-01T12:00:00Z\"}}");

		// Act
		ODataWriteVerification result = _verifier.VerifyRecord(_client, _urlBuilder, "Activity", Id,
			Json("{\"DueDate\":\"2024-01-01\"}"), new Dictionary<string, string> { ["DueDate"] = "Edm.DateTimeOffset" });

		// Assert
		result.Verified.Should().BeFalse(because: "noon UTC is midnight only in some zones, and the server's is unknown");
		result.Diverged.Should().BeEmpty(because: "it may still be the sent date");
		result.Note.Should().Contain("'DueDate'", because: "the caller is told which field was not compared")
			.And.Contain("time zone", because: "the caller is told what would have confirmed it");
	}

	[Test]
	[Description("After a chunk rolls over, a sent Id is not counted twice in the $select length: every read-back query stays under the IIS limit.")]
	public void VerifyRecords_Should_Keep_Every_Query_Under_The_Limit_When_A_Sent_Id_Rolls_Over() {
		// Arrange - a $select of "Id" plus the sent fields escapes to 898 characters, just under the drop threshold
		List<string> fields = Enumerable.Range(0, 68).Select(index => $"Column{index:D4}").Append("Extra1234").ToList();
		Uri.EscapeDataString(string.Join(",", new[] { "Id" }.Concat(fields))).Length.Should().Be(898,
			because: "the test needs a $select that is kept by serialization but over the limit when Id counts twice");
		List<ODataSentRecord> records = Enumerable.Range(0, 60)
			.Select(_ => NewGuid())
			.Select(id => new ODataSentRecord(id,
				Json("{\"Id\":\"" + id + "\"," + string.Join(",", fields.Select(field => $"\"{field}\":\"v\"")) + "}")))
			.ToList();
		List<string> urls = [];
		_client.ExecuteGetRequest(Arg.Do<string>(urls.Add), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"value\":[]}");

		// Act
		_verifier.VerifyRecords(_client, _urlBuilder, "Account", records, null, () => 60_000);

		// Assert
		urls.Count.Should().BeGreaterThan(1, because: "60 ids with this $select do not fit one query");
		urls.Should().OnlyContain(url => url.Contains("$select=", StringComparison.Ordinal),
			because: "a $select under the threshold is serialized in every chunk");
		urls.Select(url => url[(url.IndexOf('?') + 1)..].Length).Should()
			.OnlyContain(length => length <= ODataWriteVerifier.MaxQueryLength,
				because: "the chunk after a rollover is sized with the same $select it serializes");
	}

	[Test]
	[Description("A chunk read that outlasts the batch budget (for example a session recovery replaying the GET) is abandoned: its rows are unverified and no later chunk is read.")]
	public void VerifyRecords_Should_Abandon_A_Read_That_Outlasts_The_Budget() {
		// Arrange
		List<ODataSentRecord> records = Enumerable.Range(0, 100)
			.Select(_ => new ODataSentRecord(NewGuid(), Json("{\"Name\":\"x\"}")))
			.ToList();
		using System.Threading.ManualResetEventSlim release = new(false);
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(_ => {
				release.Wait(TimeSpan.FromSeconds(30));
				return "{\"value\":[]}";
			});
		System.Diagnostics.Stopwatch elapsed = System.Diagnostics.Stopwatch.StartNew();

		// Act
		IReadOnlyDictionary<string, ODataWriteVerification> outcomes = _verifier.VerifyRecords(_client, _urlBuilder,
			"Account", records, null, () => ODataWriteVerifier.MinReadBudgetMs + 200);
		elapsed.Stop();
		release.Set();

		// Assert
		elapsed.ElapsedMilliseconds.Should().BeLessThan(10_000,
			because: "the read is waited for no longer than the remaining budget");
		_client.ReceivedWithAnyArgs(1).ExecuteGetRequest(null!, 0, 0, 0);
		outcomes.Should().HaveCount(records.Count, because: "every row gets an outcome");
		outcomes.Values.Should().OnlyContain(outcome => !outcome.Verified && outcome.Note!.Contains("time budget"),
			because: "neither the slow chunk nor the ones after it were compared, and the caller is told why");
	}

	[Test]
	[Description("Without a type map, a stored GUID in another letter case loads the types once; with them it is compared as a GUID, for every row.")]
	public void VerifyRecords_Should_Load_The_Types_Once_When_A_Match_Needs_Them() {
		// Arrange
		string first = NewGuid();
		string second = NewGuid();
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($"{{\"value\":[{{\"Id\":\"{first}\",\"OwnerId\":\"{Product}\"}},{{\"Id\":\"{second}\",\"OwnerId\":\"{Product}\"}}]}}");
		int loads = 0;

		// Act
		IReadOnlyDictionary<string, ODataWriteVerification> outcomes = _verifier.VerifyRecords(_client, _urlBuilder,
			"Activity",
			[
				new ODataSentRecord(first, Json($"{{\"OwnerId\":\"{Product.ToUpperInvariant()}\"}}")),
				new ODataSentRecord(second, Json($"{{\"OwnerId\":\"{Product.ToUpperInvariant()}\"}}"))
			],
			null, () => 60_000, default, () => {
				loads++;
				return new Dictionary<string, string> { ["OwnerId"] = "Edm.Guid" };
			});

		// Assert
		loads.Should().Be(1, because: "the metadata read is paid at most once per batch");
		outcomes.Values.Should().OnlyContain(outcome => outcome.Verified && outcome.Diverged.Count == 0,
			because: "an Edm.Guid in another letter case is the sent value");
	}

	[Test]
	[Description("When the types cannot be loaded, a GUID-shaped value back in another letter case is not counted as compared: in a text column it would be another value.")]
	public void VerifyRecords_Should_Not_Count_A_Match_The_Type_Would_Decide_When_No_Types_Load() {
		// Arrange
		string id = NewGuid();
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($"{{\"value\":[{{\"Id\":\"{id}\",\"Code\":\"{Product}\",\"Name\":\"x\"}}]}}");

		// Act
		IReadOnlyDictionary<string, ODataWriteVerification> outcomes = _verifier.VerifyRecords(_client, _urlBuilder,
			"Account", [new ODataSentRecord(id, Json($"{{\"Code\":\"{Product.ToUpperInvariant()}\",\"Name\":\"x\"}}"))],
			null, () => 60_000, default, () => null);

		// Assert
		outcomes[id].Verified.Should().BeTrue(because: "Name was compared");
		outcomes[id].Diverged.Should().BeEmpty(because: "Code may still be the sent GUID");
		outcomes[id].Note.Should().Contain("'Code'", because: "verified=true must not hide a field that was not compared");
	}

	[Test]
	[Description("Values that match literally never load the type map: the metadata read is paid only when a comparison needs it.")]
	public void VerifyRecords_Should_Not_Load_The_Types_When_The_Values_Match_Literally() {
		// Arrange
		string id = NewGuid();
		_client.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($"{{\"value\":[{{\"Id\":\"{id}\",\"OwnerId\":\"{Product}\"}}]}}");
		int loads = 0;

		// Act
		IReadOnlyDictionary<string, ODataWriteVerification> outcomes = _verifier.VerifyRecords(_client, _urlBuilder,
			"Activity", [new ODataSentRecord(id, Json($"{{\"OwnerId\":\"{Product}\"}}"))], null, () => 60_000, default,
			() => {
				loads++;
				return null;
			});

		// Assert
		loads.Should().Be(0, because: "a literal match needs no type");
		outcomes[id].Verified.Should().BeTrue(because: "the field was compared");
	}

}
