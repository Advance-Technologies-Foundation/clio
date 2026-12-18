using Allure.Net.Commons;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Creatio;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// End-to-end coverage for the read-back after an OData write (ENG-107611 / clio#1995): Creatio can accept a
/// write and store a different value because an entity rule replaced it, and the write tools must say so.
/// A loopback stub plays that rule - every read answers <c>Name</c> with a fixed value - so these tests prove,
/// through the real MCP server, that the read-back is sent after the write and that its divergence reaches the
/// caller in the structured response.
/// </summary>
[TestFixture]
[Category("McpE2E.NoEnvironment")]
[AllureNUnit]
[AllureFeature(ODataUpdateTool.ToolName)]
[NonParallelizable]
public sealed class ODataWriteVerificationE2ETests {
	private const string Entity = "Contact";
	private const string RecordId = "8ecab4a1-0ca3-4515-9399-efe0a19390bd";
	private const string SentName = "Sent by the caller";

	[Test]
	[AllureTag(ODataUpdateTool.ToolName)]
	[AllureName("odata-update reports a value an entity rule replaced")]
	[AllureDescription("Runs odata-update against a stub that acks the PATCH but stores another Name, and verifies the response keeps success=true and lists Name in diverged with the sent and the stored value.")]
	[Description("odata-update reads the written field back after the PATCH and reports the replaced value in diverged.")]
	public async Task ODataUpdate_Should_Report_A_Replaced_Value() {
		// Arrange
		await using ODataPreWriteStand stand = await AllureApi.Step("Start the divergence stub and the MCP session",
			() => ODataPreWriteStand.StartAsync(RuntimeDetectionStubServer.ODataWriteDivergence, Entity));

		// Act
		CallToolResult callResult = await AllureApi.Step("Invoke odata-update through MCP", () =>
			stand.UpdateAsync(Entity, RecordId, new Dictionary<string, object?> { ["Name"] = SentName }));
		ODataWriteResponse response = EntitySchemaStructuredResultParser.Extract<ODataWriteResponse>(callResult);
		IReadOnlyList<RecordedStubRequest> requests = await AllureApi.Step("Read the requests the stub recorded",
			() => stand.GetRecordedRequestsAsync());

		// Assert
		AllureApi.Step("Assert the write is reported as successful", () =>
			response.Success.Should().BeTrue(because: $"the PATCH was accepted: {response.Error}"));
		AllureApi.Step("Assert the read-back is reported as verified", () =>
			response.Verified.Should().BeTrue(because: "the stub answered the read-back with the record"));
		AllureApi.Step("Assert the replaced field is named in diverged", () =>
			response.Diverged.Should().ContainSingle(because: "the rule replaced Name")
				.Which.Field.Should().Be("Name", because: "the divergence names the field as sent"));
		AllureApi.Step("Assert diverged carries the sent and the stored value", () => {
			response.Diverged![0].Sent.GetString().Should().Be(SentName, because: "the caller sees what it sent");
			response.Diverged[0].Stored.GetString().Should().Be(RuntimeDetectionStubServer.ODataWriteDivergenceStoredName,
				because: "the caller sees what Creatio stored");
		});
		AllureApi.Step("Assert the divergence is called out as a warning", () =>
			response.Warnings.Should().Contain(warning => warning.Contains("'Name'", StringComparison.Ordinal),
				because: "the divergence is called out as a warning"));
		AllureApi.Step("Assert the read-back is sent after the write", () => {
			int patch = requests.ToList().FindIndex(request => request.Method == "PATCH");
			int readBack = requests.ToList().FindLastIndex(request => request.Method == "GET"
				&& request.Url.Contains($"/odata/{Entity}({RecordId})?$select=Name", StringComparison.Ordinal));
			patch.Should().BeGreaterThanOrEqualTo(0, because: "the write was sent");
			readBack.Should().BeGreaterThan(patch, because: "the stored value is read after the write, not before");
		});
	}

	[Test]
	[AllureTag(ODataUpdateTool.ToolName)]
	[AllureName("odata-update compares a Date column by calendar date and a DateTime column by instant")]
	[AllureDescription("Runs odata-update with a Date and a DateTime value against a stub that reads both back as UTC midnight and declares their kinds in the entity schema, and verifies that only the DateTime reset is reported in diverged.")]
	[Description("odata-update reads the entity schema when a date reads back as UTC midnight: the Date column's calendar date matches, and the DateTime column reset to midnight is reported in diverged (ENG-107611).")]
	public async Task ODataUpdate_Should_Tell_A_Date_Column_From_A_DateTime_Reset() {
		// Arrange
		await using ODataPreWriteStand stand = await AllureApi.Step("Start the divergence stub and the MCP session",
			() => ODataPreWriteStand.StartAsync(RuntimeDetectionStubServer.ODataWriteDivergence, Entity));

		// Act
		CallToolResult callResult = await AllureApi.Step("Invoke odata-update with a Date and a DateTime value", () =>
			stand.UpdateAsync(Entity, RecordId, new Dictionary<string, object?> {
				["BirthDate"] = "1990-01-01T00:00:00+03:00",
				["DueDate"] = "2026-07-14T15:30:00Z"
			}));
		ODataWriteResponse response = EntitySchemaStructuredResultParser.Extract<ODataWriteResponse>(callResult);
		IReadOnlyList<RecordedStubRequest> requests = await AllureApi.Step("Read the requests the stub recorded",
			() => stand.GetRecordedRequestsAsync());

		// Assert
		AllureApi.Step("Assert the write is reported as successful", () =>
			response.Success.Should().BeTrue(because: $"the PATCH was accepted: {response.Error}"));
		AllureApi.Step("Assert both date fields were compared", () =>
			response.Verified.Should().BeTrue(because: "the entity schema decided both date matches"));
		AllureApi.Step("Assert only the DateTime reset is named in diverged", () =>
			response.Diverged.Should().ContainSingle(because: "the Date column kept its calendar date and the DateTime lost its time")
				.Which.Field.Should().Be("DueDate", because: "a DateTime column keeps the instant, and the stored one is another"));
		AllureApi.Step("Assert no field was left unconfirmed", () =>
			response.VerificationNote.Should().BeNull(
				because: "the Date column BirthDate was compared by its calendar date, not left unconfirmed"));
		AllureApi.Step("Assert the entity schema was read", () =>
			requests.Should().Contain(request => request.Method == "POST"
				&& request.Url.EndsWith("RuntimeEntitySchemaRequest", StringComparison.Ordinal),
				because: "$metadata types both columns alike, so the read-back asks the entity schema"));
	}

	[Test]
	[AllureTag(ODataCreateTool.ToolName)]
	[AllureName("odata-create reports a value an entity rule replaced on a created row")]
	[AllureDescription("Runs odata-create against a stub that creates the row but stores another Name, and verifies the row stays created, carries diverged, and the summary counts it.")]
	[Description("odata-create reads the created row back by Id and reports the replaced value on the row and in the summary.")]
	public async Task ODataCreate_Should_Report_A_Replaced_Value() {
		// Arrange
		await using ODataPreWriteStand stand = await AllureApi.Step("Start the divergence stub and the MCP session",
			() => ODataPreWriteStand.StartAsync(RuntimeDetectionStubServer.ODataWriteDivergence, Entity));

		// Act
		CallToolResult callResult = await AllureApi.Step("Invoke odata-create through MCP", () =>
			stand.CreateAsync(Entity, new Dictionary<string, object?> { ["Name"] = SentName }));
		ODataCreateBatchResponse response = EntitySchemaStructuredResultParser.Extract<ODataCreateBatchResponse>(callResult);
		IReadOnlyList<RecordedStubRequest> requests = await AllureApi.Step("Read the requests the stub recorded",
			() => stand.GetRecordedRequestsAsync());

		// Assert
		AllureApi.Step("Assert the row stays created", () =>
			response.Created.Should().Be(1, because: "the row was created; a replaced value does not undo the insert"));
		AllureApi.Step("Assert the summary counts the diverged row", () =>
			response.Diverged.Should().Be(1, because: "the created row was stored differently"));
		AllureApi.Step("Assert the row carries the stored value", () =>
			response.Results.Should().ContainSingle(because: "one row was sent")
				.Which.Diverged.Should().ContainSingle(because: "the rule replaced Name")
				.Which.Stored.GetString().Should().Be(RuntimeDetectionStubServer.ODataWriteDivergenceStoredName,
					because: "the caller sees what Creatio stored"));
		AllureApi.Step("Assert the created row is read back by its Id", () =>
			requests.Should().Contain(request => request.Method == "GET"
					&& request.Url.Contains($"/odata/{Entity}?$filter=", StringComparison.Ordinal),
				because: "the created row is read back by its Id"));
		AllureApi.Step("Assert the row was created with the Id clio sent", () => {
			string createdId = response.Results.Single().Id;
			requests.Should().Contain(request => request.Method == "POST"
					&& request.Url.EndsWith($"/odata/{Entity}", StringComparison.Ordinal)
					&& request.Body != null && request.Body.Contains($"\"Id\":\"{createdId}\"", StringComparison.Ordinal),
				because: "a row without an Id is sent with clio's own Id, which the site keeps");
			(response.Warnings ?? []).Should().NotContain(warning => warning.Contains("another Id", StringComparison.Ordinal),
				because: "the site kept the Id clio sent");
		});
	}

	[Test]
	[AllureTag(ODataCreateTool.ToolName)]
	[AllureName("odata-create reads back a batch of 20 rows with queries Creatio accepts")]
	[AllureDescription("Runs odata-create with 20 rows against a stub that, like Creatio, refuses a $filter of more than 16 Ids with the node count limit error, and verifies every row is still read back and compared and the summary counts no unchecked row.")]
	[Description("odata-create reads back 20 created rows in queries of at most 16 Ids, so every row is checked (ENG-107611).")]
	public async Task ODataCreate_Should_Check_Every_Row_Of_A_Batch_Over_16_Rows() {
		// Arrange
		await using ODataPreWriteStand stand = await AllureApi.Step("Start the divergence stub and the MCP session",
			() => ODataPreWriteStand.StartAsync(RuntimeDetectionStubServer.ODataWriteDivergence, Entity));
		List<Dictionary<string, object?>> rows = Enumerable.Range(1, 20)
			.Select(index => new Dictionary<string, object?> { ["Name"] = $"{SentName} {index}" })
			.ToList();

		// Act
		CallToolResult callResult = await AllureApi.Step("Invoke odata-create with 20 rows through MCP", () =>
			stand.CreateManyAsync(Entity, rows));
		ODataCreateBatchResponse response = EntitySchemaStructuredResultParser.Extract<ODataCreateBatchResponse>(callResult);
		IReadOnlyList<RecordedStubRequest> requests = await AllureApi.Step("Read the requests the stub recorded",
			() => stand.GetRecordedRequestsAsync());

		// Assert
		AllureApi.Step("Assert every row is created", () =>
			response.Created.Should().Be(20, because: "every row was posted and answered with its own Id"));
		AllureApi.Step("Assert every row is checked", () =>
			response.Results.Should().OnlyContain(row => row.Verified == true,
				because: "no read-back query may pass the node count limit Creatio refuses"));
		AllureApi.Step("Assert the summary counts no unchecked row", () =>
			response.Unchecked.Should().Be(0, because: "every created row was read back and compared"));
		AllureApi.Step("Assert every row's replaced value is reported", () =>
			response.Diverged.Should().Be(20, because: "the stub's rule replaced Name on every row"));
		AllureApi.Step("Assert the batch is read back in more than one query", () =>
			requests.Count(request => request.Method == "GET"
					&& request.Url.Contains($"/odata/{Entity}?$filter=", StringComparison.Ordinal))
				.Should().BeGreaterThan(1, because: "20 Ids do not fit one query Creatio accepts"));
	}

	[Test]
	[AllureTag(ODataUpdateTool.ToolName)]
	[AllureName("odata-update with verify=false sends no read-back")]
	[AllureDescription("Runs odata-update with verify=false against the divergence stub and verifies no keyed read follows the PATCH and the response carries no verification members.")]
	[Description("verify=false turns the read-back off: no GET of the record follows the PATCH.")]
	public async Task ODataUpdate_Should_Not_Read_Back_When_Verify_Is_False() {
		// Arrange
		await using ODataPreWriteStand stand = await AllureApi.Step("Start the divergence stub and the MCP session",
			() => ODataPreWriteStand.StartAsync(RuntimeDetectionStubServer.ODataWriteDivergence, Entity));

		// Act
		CallToolResult callResult = await AllureApi.Step("Invoke odata-update with verify=false through MCP", () =>
			stand.Session.CallToolAsync(
				ODataUpdateTool.ToolName,
				new Dictionary<string, object?> {
					["args"] = new Dictionary<string, object?> {
						["environment-name"] = stand.EnvironmentName,
						["entity"] = Entity,
						["id"] = RecordId,
						["data"] = new Dictionary<string, object?> { ["Name"] = SentName },
						["confirm"] = true,
						["verify"] = false
					}
				},
				stand.CancellationToken));
		ODataWriteResponse response = EntitySchemaStructuredResultParser.Extract<ODataWriteResponse>(callResult);
		IReadOnlyList<RecordedStubRequest> requests = await AllureApi.Step("Read the requests the stub recorded",
			() => stand.GetRecordedRequestsAsync());

		// Assert
		AllureApi.Step("Assert the write is reported as successful", () =>
			response.Success.Should().BeTrue(because: $"the PATCH was accepted: {response.Error}"));
		AllureApi.Step("Assert the response carries no verification members", () => {
			response.Verified.Should().BeNull(because: "no read-back ran");
			response.Diverged.Should().BeNull(because: "no read-back ran");
		});
		AllureApi.Step("Assert the record is not read after the PATCH", () =>
			requests.Should().NotContain(request => request.Method == "GET"
					&& request.Url.Contains($"/odata/{Entity}({RecordId})", StringComparison.Ordinal),
				because: "verify=false must not read the record"));
	}

	[Test]
	[AllureTag(ODataCreateTool.ToolName)]
	[AllureName("odata-create with verify=false sends no read-back")]
	[AllureDescription("Runs odata-create with verify=false against the divergence stub and verifies the row is POSTed without an Id of clio's, no $metadata, keyed or collection read by Id follows, and the response carries no verification members.")]
	[Description("verify=false turns the create read-back off and sends the row as written: no Id of clio's, no $metadata read for the key type, no read by Id after the POST.")]
	public async Task ODataCreate_Should_Not_Read_Back_When_Verify_Is_False() {
		// Arrange
		await using ODataPreWriteStand stand = await AllureApi.Step("Start the divergence stub and the MCP session",
			() => ODataPreWriteStand.StartAsync(RuntimeDetectionStubServer.ODataWriteDivergence, Entity));

		// Act
		CallToolResult callResult = await AllureApi.Step("Invoke odata-create with verify=false through MCP", () =>
			stand.Session.CallToolAsync(
				ODataCreateTool.ToolName,
				new Dictionary<string, object?> {
					["args"] = new Dictionary<string, object?> {
						["environment-name"] = stand.EnvironmentName,
						["entity"] = Entity,
						["rows"] = new List<Dictionary<string, object?>> { new() { ["Name"] = SentName } },
						["verify"] = false
					}
				},
				stand.CancellationToken));
		ODataCreateBatchResponse response = EntitySchemaStructuredResultParser.Extract<ODataCreateBatchResponse>(callResult);
		IReadOnlyList<RecordedStubRequest> requests = await AllureApi.Step("Read the requests the stub recorded",
			() => stand.GetRecordedRequestsAsync());

		// Assert
		AllureApi.Step("Assert the row is created", () =>
			response.Created.Should().Be(1, because: $"the row was created: {response.Error}"));
		AllureApi.Step("Assert the response carries no verification members", () => {
			response.Diverged.Should().BeNull(because: "no read-back ran");
			response.Results.Should().ContainSingle(because: "one row was sent")
				.Which.Verified.Should().BeNull(because: "no read-back ran");
		});
		AllureApi.Step("Assert the created row is not read back", () =>
			requests.Should().NotContain(request => request.Method == "GET"
					&& request.Url.Contains($"/odata/{Entity}?$filter=", StringComparison.Ordinal),
				because: "verify=false must not read the created row"));
		AllureApi.Step("Assert the row is sent as written and nothing else is read", () => {
			requests.Should().Contain(request => request.Method == "POST"
					&& request.Url.EndsWith($"/odata/{Entity}", StringComparison.Ordinal)
					&& request.Body != null && !request.Body.Contains("\"Id\"", StringComparison.Ordinal),
				because: "verify=false sends the row without an Id of clio's");
			requests.Should().NotContain(request => request.Method == "GET"
					&& (request.Url.Contains("/odata/$metadata", StringComparison.Ordinal)
						|| request.Url.Contains($"/odata/{Entity}(", StringComparison.Ordinal)),
				because: "verify=false reads neither $metadata for the key type nor a record by an Id");
		});
	}
}
