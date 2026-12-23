using System.Linq;
using System.Text.Json;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// Unit coverage for the filter-tree check <c>execute-esq</c> runs before it sends a SelectQuery: the shapes the
/// DataService answers with an opaque NullReferenceException or NotSupportedException are refused locally with the
/// offending path and the working shape, and every shape the DataService builds is still sent unchanged.
/// </summary>
[TestFixture]
[Property("Module", "McpServer")]
public sealed class ExecuteEsqFilterValidationTests {

	private const string Left = "{\"expressionType\":0,\"columnPath\":\"Name\"}";
	private const string Right = "{\"expressionType\":2,\"parameter\":{\"dataValueType\":1,\"value\":\"Acme\"}}";
	private const string Compare = "{\"filterType\":1,\"comparisonType\":3,\"leftExpression\":" + Left
		+ ",\"rightExpression\":" + Right + "}";

	[Test]
	[Category("Unit")]
	[Description("Refuses a comparison written straight at the filters root as a group (filterType 6 with leftExpression/rightExpression and no items), which the DataService answers with a NullReferenceException.")]
	public void Execute_ShouldRefuseARootComparisonWithoutAGroup() {
		// Arrange
		(ExecuteEsqTool tool, IApplicationClient client) = BuildTool();
		string filters = "{\"filterType\":6,\"comparisonType\":3,\"leftExpression\":" + Left
			+ ",\"rightExpression\":" + Right + "}";

		// Act
		ExecuteEsqResponse response = tool.Execute(Args(filters));

		// Assert
		response.Success.Should().BeFalse(because: "the DataService cannot build a group that has no items");
		client.ReceivedCalls().Should().BeEmpty(because: "the malformed filter must be refused before anything is sent");
		response.Error.Should().Contain("'query.filters'", because: "the refusal must name the offending path");
		response.Error.Should().Contain("A filter group needs 'items'; a comparison goes inside 'items'",
			because: "the agent must learn where the comparison belongs, not only that the call failed");
		response.Error.Should().Contain("\"filterType\":6,\"items\":{\"byName\":{\"filterType\":1",
			because: "the refusal must show the working group-around-comparison shape");
	}

	[Test]
	[Category("Unit")]
	[Description("Refuses a filter group that carries items but no filterType, which the DataService answers with NotSupportedException: None.")]
	public void Execute_ShouldRefuseAGroupWithoutFilterType() {
		// Arrange
		(ExecuteEsqTool tool, IApplicationClient client) = BuildTool();
		string filters = "{\"logicalOperation\":0,\"items\":{\"byName\":" + Compare + "}}";

		// Act
		ExecuteEsqResponse response = tool.Execute(Args(filters));

		// Assert
		response.Success.Should().BeFalse(because: "a filter without filterType is read as None, which the DataService refuses");
		client.ReceivedCalls().Should().BeEmpty(because: "the malformed filter must be refused before anything is sent");
		response.Error.Should().Contain("'query.filters' has no 'filterType'",
			because: "the refusal must name the path and the missing member");
		response.Error.Should().Contain("\"filterType\":6",
			because: "a node carrying items is a group, so the advice is filterType 6");
	}

	[Test]
	[Category("Unit")]
	[Description("Refuses a comparison inside a group's items that has no filterType and names its path, advising filterType 1.")]
	public void Execute_ShouldRefuseANestedComparisonWithoutFilterType() {
		// Arrange
		(ExecuteEsqTool tool, IApplicationClient client) = BuildTool();
		string filters = "{\"filterType\":6,\"items\":{\"byName\":{\"comparisonType\":3,\"leftExpression\":" + Left
			+ ",\"rightExpression\":" + Right + "}}}";

		// Act
		ExecuteEsqResponse response = tool.Execute(Args(filters));

		// Assert
		response.Success.Should().BeFalse(because: "every enabled filter needs a filterType the DataService knows");
		client.ReceivedCalls().Should().BeEmpty(because: "the malformed filter must be refused before anything is sent");
		response.Error.Should().Contain("'query.filters.items.byName' has no 'filterType'",
			because: "the refusal must point at the nested filter, not at the root");
		response.Error.Should().Contain("\"filterType\":1",
			because: "a node with a leftExpression is a comparison, so the advice is filterType 1");
	}

	[Test]
	[Category("Unit")]
	[Description("Refuses a filter group with neither items nor a comparison, which the DataService answers with a NullReferenceException.")]
	public void Execute_ShouldRefuseAGroupWithNoItems() {
		// Arrange
		(ExecuteEsqTool tool, IApplicationClient client) = BuildTool();

		// Act
		ExecuteEsqResponse response = tool.Execute(Args("{\"filterType\":6,\"logicalOperation\":0}"));

		// Assert
		response.Success.Should().BeFalse(because: "a group without items cannot be built");
		client.ReceivedCalls().Should().BeEmpty(because: "the malformed filter must be refused before anything is sent");
		response.Error.Should().Contain("'query.filters' is a filter group (filterType 6) with no 'items'",
			because: "the refusal must name the path and the missing member");
		response.Error.Should().Contain("an empty map {}",
			because: "the agent must learn how to write a group with no condition");
	}

	[TestCase("0", "0")]
	[TestCase("9", "9")]
	[TestCase("\"Bogus\"", "\"Bogus\"")]
	[TestCase("true", "a boolean")]
	[Category("Unit")]
	[Description("Refuses a filterType that names no filter kind and lists the valid kinds.")]
	public void Execute_ShouldRefuseAnUnknownFilterType(string filterType, string rendered) {
		// Arrange
		(ExecuteEsqTool tool, IApplicationClient client) = BuildTool();
		string filters = "{\"filterType\":6,\"items\":{\"byName\":{\"filterType\":" + filterType
			+ ",\"comparisonType\":3,\"leftExpression\":" + Left + ",\"rightExpression\":" + Right + "}}}";

		// Act
		ExecuteEsqResponse response = tool.Execute(Args(filters));

		// Assert
		response.Success.Should().BeFalse(because: "the DataService cannot build a filter of an unknown kind");
		client.ReceivedCalls().Should().BeEmpty(because: "the malformed filter must be refused before anything is sent");
		response.Error.Should().Contain($"'query.filters.items.byName.filterType' is {rendered}",
			because: "the refusal must name the path and echo the value that was sent");
		response.Error.Should().Contain("1 (compare)", because: "the refusal must list the kinds that work");
		response.Error.Should().Contain("6 (group)", because: "the refusal must list the kinds that work");
	}

	[Test]
	[Category("Unit")]
	[Description("Refuses the items of a nested group sent as an array instead of a map of named filters, naming the nested path.")]
	public void Execute_ShouldRefuseGroupItemsSentAsAnArray() {
		// Arrange
		(ExecuteEsqTool tool, IApplicationClient client) = BuildTool();

		// Act
		ExecuteEsqResponse response = tool.Execute(Args(
			"{\"filterType\":6,\"items\":{\"inner\":{\"filterType\":6,\"items\":[" + Compare + "]}}}"));

		// Assert
		response.Success.Should().BeFalse(because: "the DataService reads items as a map of named filters only");
		client.ReceivedCalls().Should().BeEmpty(because: "the malformed filter must be refused before anything is sent");
		response.Error.Should().Contain("'query.filters.items.inner.items' must be a map of named filters",
			because: "the refusal must name the path and the expected shape");
	}

	[Test]
	[Category("Unit")]
	[Description("Refuses a comparison that has no rightExpression, which the DataService requires for filterType 1.")]
	public void Execute_ShouldRefuseAComparisonWithoutRightExpression() {
		// Arrange
		(ExecuteEsqTool tool, IApplicationClient client) = BuildTool();
		string filters = "{\"filterType\":6,\"items\":{\"byName\":{\"filterType\":1,\"comparisonType\":3,"
			+ "\"leftExpression\":" + Left + "}}}";

		// Act
		ExecuteEsqResponse response = tool.Execute(Args(filters));

		// Assert
		response.Success.Should().BeFalse(because: "a comparison needs both sides");
		client.ReceivedCalls().Should().BeEmpty(because: "the malformed filter must be refused before anything is sent");
		response.Error.Should().Contain("'query.filters.items.byName' is a filter of kind 1 but has no 'rightExpression'",
			because: "the refusal must name the path and the missing member");
	}

	[Test]
	[Category("Unit")]
	[Description("Refuses a malformed filter inside the subFilters of an exists filter and names the nested path.")]
	public void Execute_ShouldRefuseMalformedExistsSubFilters() {
		// Arrange
		(ExecuteEsqTool tool, IApplicationClient client) = BuildTool();
		string filters = "{\"filterType\":6,\"items\":{\"hasActivity\":{\"filterType\":5,\"comparisonType\":15,"
			+ "\"leftExpression\":{\"expressionType\":0,\"columnPath\":\"[Activity:Contact].Id\"},"
			+ "\"subFilters\":{\"items\":{}}}}}";

		// Act
		ExecuteEsqResponse response = tool.Execute(Args(filters));

		// Assert
		response.Success.Should().BeFalse(because: "subFilters are built with the same rules as the root filters");
		client.ReceivedCalls().Should().BeEmpty(because: "the malformed filter must be refused before anything is sent");
		response.Error.Should().Contain("'query.filters.items.hasActivity.subFilters' has no 'filterType'",
			because: "the refusal must point at the nested subFilters path");
	}

	[TestCase("{\"filterType\":6,\"logicalOperation\":0,\"items\":{\"byName\":" + Compare + "}}")]
	[TestCase("{\"filterType\":6,\"items\":{}}")]
	[TestCase(Compare)]
	[TestCase("{\"filterType\":\"FilterGroup\",\"items\":{\"byName\":" + Compare + "}}")]
	[TestCase("{\"filterType\":6,\"items\":{\"inner\":{\"filterType\":6,\"logicalOperation\":1,\"items\":{\"a\":" + Compare
		+ ",\"b\":{\"filterType\":2,\"isNull\":true,\"leftExpression\":" + Left + "}}}}}")]
	[TestCase("{\"filterType\":6,\"items\":{\"byIds\":{\"filterType\":4,\"comparisonType\":3,\"leftExpression\":" + Left
		+ ",\"rightExpressions\":[" + Right + "]}}}")]
	[TestCase("{\"filterType\":6,\"items\":{\"off\":{\"isEnabled\":false,\"leftExpression\":" + Left + "}}}")]
	[TestCase("{\"filterType\":6,\"isEnabled\":\"false\"}")]
	[TestCase("{\"filterType\":6,\"items\":{\"range\":{\"filterType\":3,\"comparisonType\":0,\"leftExpression\":" + Left
		+ ",\"rightLessExpression\":" + Right + ",\"rightGreaterExpression\":" + Right + "}}}")]
	[TestCase("{\"filterType\":6,\"items\":{\"hasActivity\":{\"filterType\":5,\"comparisonType\":15,"
		+ "\"leftExpression\":{\"expressionType\":0,\"columnPath\":\"[Activity:Contact].Id\"},"
		+ "\"subFilters\":{\"filterType\":6,\"items\":{\"byName\":" + Compare + "}}}}}")]
	[TestCase("{\"filterType\":6,\"FilterType\":1,\"comparisonType\":3,\"leftExpression\":" + Left
		+ ",\"rightExpression\":" + Right + "}")]
	[TestCase("{\"filterType\":\"6\",\"items\":{\"byName\":" + Compare + "}}")]
	[TestCase("{\"filterType\":6,\"items\":{\"hasActivity\":{\"filterType\":5,\"comparisonType\":15,"
		+ "\"leftExpression\":{\"expressionType\":0,\"columnPath\":\"[Activity:Contact].Id\"},"
		+ "\"subFilters\":{\"isEnabled\":false,\"items\":[]}}}}")]
	[Category("Unit")]
	[Description("Sends unchanged every filter shape the DataService builds, and the shapes a lenient binder may accept: groups, an empty group, a root comparison, a filterType written as its name or as a numeric string, nested groups, an in filter, a between filter, an exists filter with subFilters, a disabled malformed item, root or subFilters (isEnabled as false or as text), and a member sent twice in two cases where the last one makes it buildable.")]
	public void Execute_ShouldSendABuildableFilterUnchanged(string filters) {
		// Arrange
		(ExecuteEsqTool tool, IApplicationClient client) = BuildTool();
		ExecuteEsqArgs args = Args(filters);

		// Act
		ExecuteEsqResponse response = tool.Execute(args);

		// Assert
		response.Success.Should().BeTrue(because: $"the DataService builds this filter, so it must still run: {response.Error}");
		client.Received(1).ExecutePostRequest(Arg.Any<string>(), args.Query.GetRawText(), Arg.Any<int>(),
			Arg.Any<int>(), Arg.Any<int>());
	}

	[TestCase("{\"filterType\":3,\"comparisonType\":0,\"leftExpression\":" + Left + ",\"rightLessExpression\":" + Right + "}",
		"'query.filters' is a filter of kind 3 but has no 'rightGreaterExpression'")]
	[TestCase("{\"filterType\":4,\"comparisonType\":3,\"leftExpression\":" + Left + ",\"rightExpressions\":" + Right + "}",
		"'query.filters.rightExpressions' must be a non-empty array of expressions, not an object")]
	[TestCase("{\"filterType\":4,\"comparisonType\":3,\"leftExpression\":" + Left + ",\"rightExpressions\":[]}",
		"'query.filters.rightExpressions' must be a non-empty array of expressions, not an empty array")]
	[TestCase("{\"filterType\":2,\"isNull\":true}", "'query.filters' is a filter of kind 2 but has no 'leftExpression'")]
	[TestCase("{\"filterType\":7,\"comparisonType\":15}", "'query.filters' is a filter of kind 7 but has no 'segmentFilterOptions'")]
	[TestCase("{\"filterType\":6,\"items\":{\"hasActivity\":{\"filterType\":5,\"comparisonType\":15,"
		+ "\"subFilters\":{\"filterType\":6,\"items\":{}}}}}",
		"'query.filters.items.hasActivity' is a filter of kind 5 but has no 'leftExpression'")]
	[TestCase("{\"filterType\":6,\"items\":{\"empty\":null}}",
		"'query.filters.items.empty' must be a filter object, not null")]
	[Category("Unit")]
	[Description("Refuses a between, in, is-null, segment or exists filter that lacks a member its kind needs, an in filter whose value list is not a non-empty array, and a null item inside a group's items, naming the path and what is missing or wrong.")]
	public void Execute_ShouldRefuseAFilterMissingAMemberItsKindNeeds(string filters, string expected) {
		// Arrange
		(ExecuteEsqTool tool, IApplicationClient client) = BuildTool();

		// Act
		ExecuteEsqResponse response = tool.Execute(Args(filters));

		// Assert
		response.Success.Should().BeFalse(because: "the DataService checks these members and fails without them");
		client.ReceivedCalls().Should().BeEmpty(because: "the malformed filter must be refused before anything is sent");
		response.Error.Should().Contain(expected, because: "the refusal must name the path and what is missing or wrong");
	}

	[Test]
	[Category("Unit")]
	[Description("Caps a long numeric filterType echoed into the refusal, so a caller's oversized number does not come back whole.")]
	public void Execute_ShouldCapALongNumericFilterTypeInTheRefusal() {
		// Arrange
		(ExecuteEsqTool tool, IApplicationClient client) = BuildTool();
		string digits = new('9', 5000);

		// Act
		ExecuteEsqResponse response = tool.Execute(Args("{\"filterType\":" + digits + ",\"items\":{}}"));

		// Assert
		response.Success.Should().BeFalse(because: "the number is no filter kind");
		client.ReceivedCalls().Should().BeEmpty(because: "the malformed filter must be refused before anything is sent");
		response.Error.Should().NotContain(digits, because: "the echoed value is capped like a caller key");
		response.Error!.Length.Should().BeLessThan(2000, because: "the refusal must not grow with the caller's number");
	}

	[TestCase("{\"filterType\":6,\"comparisonType\":3,\"leftExpression\":" + Left + ",\"rightExpression\":" + Right
		+ ",\"items\":{}}", "'query.filters'")]
	[TestCase("{\"filterType\":6,\"items\":{\"inner\":{\"filterType\":6,\"leftExpression\":" + Left
		+ ",\"rightExpression\":" + Right + ",\"items\":{\"byName\":" + Compare + "}}}}", "'query.filters.items.inner'")]
	[Category("Unit")]
	[Description("Runs a filter group that carries a comparison next to its items, since the DataService builds it, and warns with the group's path that the comparison is ignored and belongs inside items.")]
	public void Execute_ShouldWarn_WhenAGroupCarriesAComparisonNextToItsItems(string filters, string path) {
		// Arrange
		(ExecuteEsqTool tool, IApplicationClient client) = BuildTool();
		ExecuteEsqArgs args = Args(filters);

		// Act
		ExecuteEsqResponse response = tool.Execute(args);

		// Assert
		response.Success.Should().BeTrue(because: $"the DataService builds the group from its items, so it runs: {response.Error}");
		client.Received(1).ExecutePostRequest(Arg.Any<string>(), args.Query.GetRawText(), Arg.Any<int>(),
			Arg.Any<int>(), Arg.Any<int>());
		response.Warnings.Should().ContainSingle(because: "exactly one group carries an ignored comparison")
			.Which.Should().Contain($"{path} is a filter group (filterType 6)",
				because: "the warning must name the group whose comparison is lost");
		response.Warnings![0].Should().Contain("ignores its 'leftExpression', 'rightExpression'",
			because: "the agent must learn which members the DataService did not read");
		response.Warnings[0].Should().Contain("Move the comparison into", because: "the warning must say where it belongs");
	}

	[Test]
	[Category("Unit")]
	[Description("Omits the warnings field for a plain filter group, so a canonical query answers exactly as before.")]
	public void Execute_ShouldNotWarn_WhenAGroupCarriesOnlyItems() {
		// Arrange
		(ExecuteEsqTool tool, _) = BuildTool();

		// Act
		ExecuteEsqResponse response = tool.Execute(Args("{\"filterType\":6,\"items\":{\"byName\":" + Compare + "}}"));

		// Assert
		response.Success.Should().BeTrue(because: $"the filter is well formed: {response.Error}");
		response.Warnings.Should().BeNull(because: "there is nothing to note about a canonical query");
	}

	[Test]
	[Category("Unit")]
	[Description("Keeps the unknown-member warning when the filter check refuses the query, so the agent fixes both in one retry.")]
	public void Execute_ShouldKeepAShapeWarning_WhenTheFilterIsRefused() {
		// Arrange
		(ExecuteEsqTool tool, IApplicationClient client) = BuildTool();
		ExecuteEsqArgs args = new() {
			EnvironmentName = "dev",
			Query = JsonDocument.Parse("{\"rootSchemaName\":\"Account\",\"operationType\":0,\"someFutureFlag\":true,"
				+ "\"filters\":{\"filterType\":6}}").RootElement.Clone()
		};

		// Act
		ExecuteEsqResponse response = tool.Execute(args);

		// Assert
		response.Success.Should().BeFalse(because: "a group without items cannot be built");
		client.ReceivedCalls().Should().BeEmpty(because: "the malformed filter must be refused before anything is sent");
		response.Warnings.Should().ContainSingle(because: "the unknown member found before the refusal must not be lost")
			.Which.Should().Contain("'someFutureFlag'", because: "the warning names the member");
	}

	[Test]
	[Category("Unit")]
	[Description("Keeps the ignored-comparison warning of an outer group when a filter inside its items is refused.")]
	public void Execute_ShouldKeepAnIgnoredComparisonWarning_WhenANestedFilterIsRefused() {
		// Arrange
		(ExecuteEsqTool tool, IApplicationClient client) = BuildTool();
		string filters = "{\"filterType\":6,\"leftExpression\":" + Left + ",\"rightExpression\":" + Right
			+ ",\"items\":{\"broken\":{\"filterType\":1,\"leftExpression\":" + Left + "}}}";

		// Act
		ExecuteEsqResponse response = tool.Execute(Args(filters));

		// Assert
		response.Success.Should().BeFalse(because: "the nested comparison has no rightExpression");
		client.ReceivedCalls().Should().BeEmpty(because: "the malformed filter must be refused before anything is sent");
		response.Error.Should().Contain("'query.filters.items.broken'", because: "the refusal names the nested path");
		response.Warnings.Should().ContainSingle(because: "the outer group's ignored comparison was found before the refusal")
			.Which.Should().Contain("'query.filters' is a filter group", because: "the warning names the outer group");
	}

	[TestCase(",\"leftExpression\":" + Left + ",\"rightExpression\":" + Right, "\"filterType\":1 (compare)")]
	[TestCase(",\"leftExpression\":" + Left, "\"filterType\":1 (compare)")]
	[TestCase(",\"leftExpression\":" + Left + ",\"rightExpressions\":[" + Right + "]", "\"filterType\":4 (in)")]
	[TestCase(",\"rightExpressions\":[" + Right + "]", "\"filterType\":4 (in)")]
	[TestCase(",\"leftExpression\":" + Left + ",\"rightLessExpression\":" + Right + ",\"rightGreaterExpression\":" + Right,
		"\"filterType\":3 (between)")]
	[TestCase(",\"rightGreaterExpression\":" + Right, "\"filterType\":3 (between)")]
	[Category("Unit")]
	[Description("Advises the filter kind whose server-side builder reads the stray members - in (4) for rightExpressions, between (3) for rightLessExpression or rightGreaterExpression, compare (1) otherwise - so following the warning yields a filter the DataService builds instead of a new refusal.")]
	public void Execute_ShouldAdviseTheMatchingFilterKind_WhenAGroupCarriesAComparisonNextToItsItems(
		string strayMembers, string advisedKind) {
		// Arrange
		(ExecuteEsqTool tool, _) = BuildTool();
		string filters = "{\"filterType\":6" + strayMembers + ",\"items\":{\"byName\":" + Compare + "}}";

		// Act
		ExecuteEsqResponse response = tool.Execute(Args(filters));

		// Assert
		response.Success.Should().BeTrue(because: $"the DataService builds the group from its items, so it runs: {response.Error}");
		response.Warnings.Should().ContainSingle(because: "one group carries an ignored comparison")
			.Which.Should().Contain($"as its own filter with {advisedKind}",
				because: "the advised kind must be the one that reads the members the caller sent");
	}

	[TestCase(",\"rightExpressions\":[]")]
	[TestCase(",\"leftExpression\":{}")]
	[TestCase(",\"leftExpression\":{},\"rightExpressions\":[],\"rightExpression\":null")]
	[Category("Unit")]
	[Description("Does not warn about members next to a group's items that carry no comparison - an empty array, an empty object or null - because the DataService loses nothing by ignoring them.")]
	public void Execute_ShouldNotWarn_WhenTheMembersNextToItemsCarryNoComparison(string emptyMembers) {
		// Arrange
		(ExecuteEsqTool tool, _) = BuildTool();
		string filters = "{\"filterType\":6" + emptyMembers + ",\"items\":{\"byName\":" + Compare + "}}";

		// Act
		ExecuteEsqResponse response = tool.Execute(Args(filters));

		// Assert
		response.Success.Should().BeTrue(because: $"the filter is buildable: {response.Error}");
		response.Warnings.Should().BeNull(because: "an empty member next to items holds no condition that could be lost");
	}

	[Test]
	[Category("Unit")]
	[Description("Lists at most MaxFilterWarnings ignored-comparison warnings and counts the rest in one closing line, so the response does not grow with the number of offending groups.")]
	public void Execute_ShouldCapTheIgnoredComparisonWarnings() {
		// Arrange
		(ExecuteEsqTool tool, _) = BuildTool();
		const int groups = ExecuteEsqFilterValidator.MaxFilterWarnings + 3;
		string strayGroup = "{\"filterType\":6,\"leftExpression\":" + Left + ",\"rightExpression\":" + Right
			+ ",\"items\":{}}";
		string items = string.Join(",", Enumerable.Range(1, groups).Select(index => $"\"g{index}\":{strayGroup}"));
		string filters = "{\"filterType\":6,\"items\":{" + items + "}}";

		// Act
		ExecuteEsqResponse response = tool.Execute(Args(filters));

		// Assert
		response.Success.Should().BeTrue(because: $"every group is buildable: {response.Error}");
		response.Warnings.Should().HaveCount(ExecuteEsqFilterValidator.MaxFilterWarnings + 1,
			because: "the first warnings are listed verbatim and the rest are counted in one line");
		response.Warnings!.Take(ExecuteEsqFilterValidator.MaxFilterWarnings).Should().OnlyContain(
			warning => warning.Contains("is a filter group (filterType 6)"),
			because: "the listed warnings are the ordinary per-group warnings");
		response.Warnings![^1].Should().StartWith("... and 3 more filter group(s)",
			because: "the closing line must count the groups that were not listed");
	}

	private static ExecuteEsqArgs Args(string filters) => new() {
		EnvironmentName = "dev",
		Query = JsonDocument.Parse("{\"rootSchemaName\":\"Account\",\"operationType\":0,\"allColumns\":false,"
			+ "\"columns\":{\"items\":{\"Id\":{\"expression\":{\"expressionType\":0,\"columnPath\":\"Id\"}}}},"
			+ "\"filters\":" + filters + "}").RootElement.Clone()
	};

	private static (ExecuteEsqTool Tool, IApplicationClient Client) BuildTool() {
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		IToolCommandResolver commandResolver = Substitute.For<IToolCommandResolver>();
		commandResolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(client);
		commandResolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		urlBuilder.Build(Arg.Any<ServiceUrlBuilder.KnownRoute>()).Returns("http://creatio/DataService/json/SyncReply/SelectQuery");
		client.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("{\"success\":true,\"rows\":[{\"Id\":\"a1\"}]}");
		return (new ExecuteEsqTool(commandResolver), client);
	}
}
