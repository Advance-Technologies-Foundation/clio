using System.Text.Json;
using Allure.NUnit;
using Allure.NUnit.Attributes;
using Clio.Command.McpServer.Tools;
using Clio.Mcp.E2E.Support.Mcp;
using Clio.Mcp.E2E.Support.Results;
using FluentAssertions;
using ModelContextProtocol.Protocol;

namespace Clio.Mcp.E2E;

/// <summary>
/// execute-esq refuses a filter tree the DataService cannot build - a comparison at the filters root written as a
/// group, a filter without filterType - with the offending path and the working shape, instead of letting the
/// DataService answer with an opaque NullReferenceException or NotSupportedException. The check runs before any
/// environment is resolved, so the refusals are provable without a stand; a buildable filter gets past it and
/// reaches the (missing) environment.
/// </summary>
[TestFixture]
[Category("McpE2E.NoEnvironment")]
[AllureNUnit]
[AllureFeature(ExecuteEsqTool.ToolName)]
[NonParallelizable]
public sealed class ExecuteEsqFilterValidationE2ETests : McpContractFixtureBase {

	private const string Left = "{\"expressionType\":0,\"columnPath\":\"Name\"}";
	private const string Right = "{\"expressionType\":2,\"parameter\":{\"dataValueType\":1,\"value\":\"Supervisor\"}}";

	[Test]
	[AllureTag(ExecuteEsqTool.ToolName)]
	[AllureName("execute-esq refuses a comparison placed at the filters root without a group")]
	[AllureDescription("Sends filterType 6 with leftExpression/rightExpression and no items through the real MCP server and verifies the refusal names the path and says the comparison goes inside items.")]
	[Description("execute-esq refuses a root comparison written as a group without items, naming query.filters and the items rule.")]
	public async Task ExecuteEsq_Should_Refuse_A_Root_Comparison_Without_A_Group() {
		// Arrange
		await using var arrange = Arrange(TimeSpan.FromMinutes(3));
		string filters = "{\"filterType\":6,\"comparisonType\":3,\"leftExpression\":" + Left
			+ ",\"rightExpression\":" + Right + "}";

		// Act
		ExecuteEsqResponse response = await CallAsync(arrange, filters, out _);

		// Assert
		response.Success.Should().BeFalse(because: "a group without items cannot be built by the DataService");
		response.Error.Should().Contain("'query.filters'", because: "the refusal names the offending path");
		response.Error.Should().Contain("a comparison goes inside 'items'",
			because: "the agent must learn where the comparison belongs, and the environment is never reached to say otherwise");
	}

	[Test]
	[AllureTag(ExecuteEsqTool.ToolName)]
	[AllureName("execute-esq refuses a filter group without filterType")]
	[AllureDescription("Sends a group with items and no filterType through the real MCP server and verifies the refusal names the missing member and advises filterType 6.")]
	[Description("execute-esq refuses a group with no filterType, naming query.filters and filterType 6.")]
	public async Task ExecuteEsq_Should_Refuse_A_Group_Without_FilterType() {
		// Arrange
		await using var arrange = Arrange(TimeSpan.FromMinutes(3));
		string filters = "{\"items\":{\"byName\":{\"filterType\":1,\"comparisonType\":3,\"leftExpression\":" + Left
			+ ",\"rightExpression\":" + Right + "}}}";

		// Act
		ExecuteEsqResponse response = await CallAsync(arrange, filters, out _);

		// Assert
		response.Success.Should().BeFalse(because: "a filter without filterType is read as None, which the DataService refuses");
		response.Error.Should().Contain("'query.filters' has no 'filterType'",
			because: "the refusal names the path and the missing member");
		response.Error.Should().Contain("\"filterType\":6", because: "a node with items is a group");
	}

	[Test]
	[AllureTag(ExecuteEsqTool.ToolName)]
	[AllureName("execute-esq refuses an in filter with an empty value list")]
	[AllureDescription("Sends an in filter whose rightExpressions is an empty array through the real MCP server and verifies the refusal names the member and asks for a non-empty array.")]
	[Description("ENG-110748: execute-esq refuses an in filter with rightExpressions [], which the DataService turns into SQL the database refuses.")]
	public async Task ExecuteEsq_Should_Refuse_An_In_Filter_With_An_Empty_Value_List() {
		// Arrange
		await using var arrange = Arrange(TimeSpan.FromMinutes(3));
		string filters = "{\"filterType\":6,\"items\":{\"byName\":{\"filterType\":4,\"comparisonType\":3,\"leftExpression\":"
			+ Left + ",\"rightExpressions\":[]}}}";

		// Act
		ExecuteEsqResponse response = await CallAsync(arrange, filters, out _);

		// Assert
		response.Success.Should().BeFalse(because: "an in filter with no values cannot be run");
		response.Error.Should().Contain("'query.filters.items.byName.rightExpressions' must be a non-empty array of expressions",
			because: "the refusal names the member and the shape that works, before the environment is reached");
	}

	[Test]
	[AllureTag(ExecuteEsqTool.ToolName)]
	[AllureName("execute-esq lets a buildable filter through to the environment")]
	[AllureDescription("Sends a group holding one comparison through the real MCP server and verifies it passes the filter check and fails only on the unregistered environment.")]
	[Description("execute-esq sends a well-formed filter group on, so the call fails on the missing environment, not on the filter.")]
	public async Task ExecuteEsq_Should_Let_A_Buildable_Filter_Reach_The_Environment() {
		// Arrange
		await using var arrange = Arrange(TimeSpan.FromMinutes(3));
		string filters = "{\"filterType\":6,\"items\":{\"byName\":{\"filterType\":1,\"comparisonType\":3,\"leftExpression\":"
			+ Left + ",\"rightExpression\":" + Right + "}}}";

		// Act
		ExecuteEsqResponse response = await CallAsync(arrange, filters, out string environmentName);

		// Assert
		response.Success.Should().BeFalse(because: "the environment is not registered");
		response.Error.Should().Contain(environmentName,
			because: "a well-formed filter must pass the check and fail only where the environment is resolved");
	}

	[Test]
	[AllureTag(ExecuteEsqTool.ToolName)]
	[AllureName("execute-esq warns that a comparison next to a group's items is ignored")]
	[AllureDescription("Sends a group carrying leftExpression/rightExpression next to its items through the real MCP server and verifies it passes the filter check, reaches the (unregistered) environment, and still carries the warning naming the group.")]
	[Description("execute-esq lets a group with a comparison next to its items through, with a warning naming query.filters that the comparison is ignored.")]
	public async Task ExecuteEsq_Should_Warn_That_A_Comparison_Next_To_Items_Is_Ignored() {
		// Arrange
		await using var arrange = Arrange(TimeSpan.FromMinutes(3));
		string filters = "{\"filterType\":6,\"comparisonType\":3,\"leftExpression\":" + Left
			+ ",\"rightExpression\":" + Right + ",\"items\":{}}";

		// Act
		ExecuteEsqResponse response = await CallAsync(arrange, filters, out string environmentName);

		// Assert
		response.Error.Should().Contain(environmentName,
			because: "the group is buildable, so it must pass the check and fail only where the environment is resolved");
		response.Warnings.Should().ContainSingle(because: "the ignored comparison is reported even when the call later fails")
			.Which.Should().Contain("'query.filters' is a filter group (filterType 6)",
				because: "the warning names the group whose comparison the DataService would drop");
	}

	[Test]
	[AllureTag(ExecuteEsqTool.ToolName)]
	[AllureName("execute-esq advises the in kind for rightExpressions next to a group's items")]
	[AllureDescription("Sends a group carrying leftExpression/rightExpressions next to its items through the real MCP server and verifies the warning advises an in filter (filterType 4), the kind that reads rightExpressions, not a compare filter.")]
	[Description("execute-esq's ignored-comparison warning advises \"filterType\":4 when the stray members are an in comparison.")]
	public async Task ExecuteEsq_Should_Advise_The_In_Kind_For_Stray_RightExpressions() {
		// Arrange
		await using var arrange = Arrange(TimeSpan.FromMinutes(3));
		string filters = "{\"filterType\":6,\"comparisonType\":3,\"leftExpression\":" + Left
			+ ",\"rightExpressions\":[" + Right + "],\"items\":{}}";

		// Act
		ExecuteEsqResponse response = await CallAsync(arrange, filters, out _);

		// Assert
		response.Warnings.Should().ContainSingle(because: "one group carries an ignored comparison")
			.Which.Should().Contain("as its own filter with \"filterType\":4 (in)",
				because: "a compare filter cannot read rightExpressions, so advising kind 1 would lead to a refusal");
	}

	private static Task<ExecuteEsqResponse> CallAsync(ArrangeContext arrange, string filters, out string environmentName) {
		environmentName = $"missing-esq-filter-env-{Guid.NewGuid():N}";
		JsonElement query = JsonDocument.Parse("{\"rootSchemaName\":\"Contact\",\"operationType\":0,\"allColumns\":false,"
			+ "\"columns\":{\"items\":{\"Id\":{\"expression\":{\"expressionType\":0,\"columnPath\":\"Id\"}}}},"
			+ "\"filters\":" + filters + "}").RootElement.Clone();
		return SendAsync(arrange, environmentName, query);
	}

	private static async Task<ExecuteEsqResponse> SendAsync(ArrangeContext arrange, string environmentName, JsonElement query) {
		CallToolResult callResult = await arrange.Session.CallToolAsync(
			ExecuteEsqTool.ToolName,
			new Dictionary<string, object?> {
				["args"] = new Dictionary<string, object?> {
					["environment-name"] = environmentName,
					["query"] = query
				}
			},
			arrange.CancellationTokenSource.Token);
		callResult.IsError.Should().NotBeTrue(because: "a filter refusal is a structured failure, not a protocol error");
		return EntitySchemaStructuredResultParser.Extract<ExecuteEsqResponse>(callResult);
	}
}
