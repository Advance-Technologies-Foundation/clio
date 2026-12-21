using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Clio.Command.Filters;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.Filters;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class EsqFilterReaderTests {

	private const string Left = "\"leftExpression\": { \"expressionType\": 0, \"columnPath\": \"Priority\" }";
	private const string Parameter = "{ \"expressionType\": 2, \"parameter\": { \"dataValueType\": 10, \"value\": \"ae6c95b8-0000-0000-0000-000000000001\" } }";

	private static IReadOnlyList<string> ReadShapeErrors(string leaf) {
		using JsonDocument group = JsonDocument.Parse(
			"{ \"filterType\": 6, \"logicalOperation\": 0, \"items\": { \"Leaf\": " + leaf + " } }");
		return EsqFilterShapeError.ToMessages(EsqFilterReader.Read(group.RootElement, "filter").ShapeErrors);
	}

	[TestCase("{ \"c1\": " + Parameter + " }", "an object", TestName = "In filter with a keyed map of values")]
	[TestCase("[]", "an empty array", TestName = "In filter with no values")]
	[TestCase("null", "null", TestName = "In filter with null values")]
	[TestCase("[\"ae6c95b8-0000-0000-0000-000000000001\"]", "an array holding a value that is not an expression object",
		TestName = "In filter with plain values instead of expressions")]
	[Description("ENG-110748: an in filter whose rightExpressions is not a non-empty array is reported at the leaf's path, saying what it got.")]
	public void Read_Should_Report_An_In_Filter_Without_An_Array_Of_Values(string rightExpressions, string got) {
		// Arrange
		string leaf = "{ \"filterType\": 4, \"comparisonType\": 3, " + Left + ", \"rightExpressions\": " + rightExpressions + " }";

		// Act
		IReadOnlyList<string> errors = ReadShapeErrors(leaf);

		// Assert
		errors.Should().ContainSingle(because: "the runtime drops this condition and the widget shows a wrong number")
			.Which.Should().Be($"filter.items.Leaf: an in filter (filterType 4) needs 'rightExpressions' as a non-empty array of expressions, got {got}",
				because: "the error names the leaf and the shape that works");
	}

	[Test]
	[Description("An in filter with no rightExpressions member at all is reported.")]
	public void Read_Should_Report_An_In_Filter_Without_Values() {
		// Arrange
		string leaf = "{ \"filterType\": 4, \"comparisonType\": 3, " + Left + " }";

		// Act
		IReadOnlyList<string> errors = ReadShapeErrors(leaf);

		// Assert
		errors.Should().ContainSingle(because: "a missing value list is the same lost condition")
			.Which.Should().EndWith("got none", because: "the agent learns the member is absent");
	}

	[Test]
	[Description("An in filter with an array of values passes.")]
	public void Read_Should_Accept_An_In_Filter_With_An_Array_Of_Values() {
		// Arrange
		string leaf = "{ \"filterType\": 4, \"comparisonType\": 3, " + Left + ", \"rightExpressions\": [" + Parameter + "] }";

		// Act
		IReadOnlyList<string> errors = ReadShapeErrors(leaf);

		// Assert
		errors.Should().BeEmpty(because: "this is the shape the runtime builds");
	}

	[TestCase("{ \"filterType\": 1, \"comparisonType\": 3, " + Left + ", \"rightExpressions\": [" + Parameter + "] }",
		"a compare filter (filterType 1) needs 'rightExpression' as an expression object, got none",
		TestName = "Compare filter with the in filter's value list")]
	[TestCase("{ \"filterType\": 3, \"comparisonType\": 3, " + Left + ", \"rightLessExpression\": " + Parameter + " }",
		"a between filter (filterType 3) needs 'rightGreaterExpression' as an expression object, got none",
		TestName = "Between filter with one bound")]
	[TestCase("{ \"filterType\": 2, \"comparisonType\": 1 }",
		"an is-null filter (filterType 2) needs 'leftExpression' as an expression object, got none",
		TestName = "Is-null filter without a column")]
	[TestCase("{ \"filterType\": 6, \"items\": [] }",
		"a filter group needs 'items' as a map of named filters, got an empty array",
		TestName = "Nested group with an array of items")]
	[Description("Every leaf kind is reported when it lacks an expression its filterType needs, and a nested group whose items are not a map.")]
	public void Read_Should_Report_A_Leaf_Without_The_Expressions_Its_Kind_Needs(string leaf, string expected) {
		// Act
		IReadOnlyList<string> errors = ReadShapeErrors(leaf);

		// Assert
		errors.Should().ContainSingle(because: "the runtime cannot build this node")
			.Which.Should().Be("filter.items.Leaf: " + expected, because: "the error names the node and the missing part");
	}

	[Test]
	[Description("A broken leaf inside an exists filter's subFilters is reported at its own path.")]
	public void Read_Should_Check_The_SubFilters_Of_An_Exists_Filter() {
		// Arrange
		string leaf = "{ \"filterType\": 5, \"comparisonType\": 15, \"leftExpression\": { \"expressionType\": 0, \"columnPath\": \"[Activity:Account].Id\" }, "
			+ "\"subFilters\": { \"filterType\": 6, \"items\": { \"Inner\": { \"filterType\": 4, " + Left + ", \"rightExpressions\": {} } } } }";

		// Act
		IReadOnlyList<string> errors = ReadShapeErrors(leaf);

		// Assert
		errors.Should().ContainSingle(because: "the sub-query loses the inner condition the same way")
			.Which.Should().StartWith("filter.items.Leaf.subFilters.items.Inner: ", because: "the path leads to the inner leaf");
	}

	[Test]
	[Description("A broken leaf inside the subFilters of a sub-query expression is reported at its own path.")]
	public void Read_Should_Check_The_SubFilters_Of_A_SubQuery_Expression() {
		// Arrange
		string leaf = "{ \"filterType\": 1, \"comparisonType\": 7, \"leftExpression\": { \"expressionType\": 3, "
			+ "\"columnPath\": \"[Activity:Account].Id\", \"functionType\": 2, \"aggregationType\": 1, \"subFilters\": { "
			+ "\"filterType\": 6, \"items\": { \"Inner\": { \"filterType\": 4, " + Left + " } } } }, \"rightExpression\": " + Parameter + " }";

		// Act
		IReadOnlyList<string> errors = ReadShapeErrors(leaf);

		// Assert
		errors.Should().ContainSingle(because: "the sub-query loses the inner condition the same way")
			.Which.Should().StartWith("filter.items.Leaf.leftExpression.subFilters.items.Inner: ",
				because: "the path leads to the inner leaf");
	}

	[Test]
	[Description("At most ten broken leaves are listed; one more line counts the rest, so the response does not grow with the body.")]
	public void Read_Should_List_At_Most_Ten_Errors() {
		// Arrange
		string items = string.Join(", ", Enumerable.Range(1, 12).Select(index => $"\"L{index}\": {{ \"filterType\": 2 }}"));
		using JsonDocument group = JsonDocument.Parse("{ \"filterType\": 6, \"items\": { " + items + " } }");

		// Act
		IReadOnlyList<string> errors = EsqFilterShapeError.ToMessages(EsqFilterReader.Read(group.RootElement, "filter").ShapeErrors);

		// Assert
		errors.Should().HaveCount(11, because: "ten leaves are listed and one line counts the rest");
		errors[^1].Should().Be("2 more stored filter leaves with a broken shape are not listed.",
			because: "the agent learns that more leaves need the same fix");
	}

	[TestCase("{ \"filterType\": 4, \"isEnabled\": false, " + Left + ", \"rightExpressions\": {} }",
		TestName = "Disabled leaf")]
	[TestCase("{ \"filterType\": 5, \"comparisonType\": 15, " + Left + ", \"subFilters\": { \"filterType\": 6, \"isEnabled\": false, "
		+ "\"items\": { \"Inner\": { \"filterType\": 4, " + Left + ", \"rightExpressions\": [] } } } }",
		TestName = "Disabled subFilters group")]
	[Description("A disabled leaf or group is not checked: the runtime ignores it.")]
	public void Read_Should_Skip_What_Is_Disabled(string leaf) {
		// Act
		IReadOnlyList<string> errors = ReadShapeErrors(leaf);

		// Assert
		errors.Should().BeEmpty(because: "a disabled filter cannot change the widget's number");
	}

	[TestCase("{ \"filterType\": 1, \"comparisonType\": 3, " + Left + ", \"rightExpression\": " + Parameter + ", \"subFilters\": {} }",
		TestName = "Compare filter with stray subFilters")]
	[TestCase("{ \"filterType\": 2, \"comparisonType\": 1, \"leftExpression\": { \"expressionType\": 0, \"columnPath\": \"Priority\", "
		+ "\"subFilters\": {} } }", TestName = "Column expression with stray subFilters")]
	[Description("subFilters the runtime does not read - next to a compare filter or on a column expression - are not checked.")]
	public void Read_Should_Ignore_SubFilters_The_Runtime_Does_Not_Read(string leaf) {
		// Act
		IReadOnlyList<string> errors = ReadShapeErrors(leaf);

		// Assert
		errors.Should().BeEmpty(because: "only an exists filter and a sub-query build their subFilters");
	}

	[Test]
	[Description("A disabled group is not read: the runtime ignores it, so neither its shape nor its columns are checked.")]
	public void Read_Should_Skip_A_Disabled_Group() {
		// Arrange
		using JsonDocument disabledRoot = JsonDocument.Parse(
			"{ \"filterType\": 6, \"isEnabled\": false, \"items\": { \"Leaf\": { \"filterType\": 2, " + Left + " } } }");
		using JsonDocument disabledSubFilters = JsonDocument.Parse(
			"{ \"filterType\": 6, \"items\": { \"Leaf\": { \"filterType\": 5, \"comparisonType\": 15, " + Left
			+ ", \"subFilters\": { \"filterType\": 6, \"isEnabled\": false, \"items\": [] } } } }");

		// Act
		EsqFilterRead root = EsqFilterReader.Read(disabledRoot.RootElement, "filter");
		EsqFilterRead exists = EsqFilterReader.Read(disabledSubFilters.RootElement, "filter");

		// Assert
		root.Group.Should().BeNull(because: "a disabled filter group adds no condition to the query");
		exists.Group!.Items.Should().ContainSingle(because: "the enabled exists leaf is read")
			.Which.Should().BeOfType<EsqFilterLeafNode>(because: "the item is a leaf")
			.Which.SubFilters.Should().BeNull(because: "a disabled subFilters group adds no condition to the sub-query");
		exists.ShapeErrors.Should().BeEmpty(because: "the broken items of a disabled group cannot break the query");
	}

	[Test]
	[Description("No stored filter harvested from product page schemas is reported.")]
	public void Read_Should_Accept_Every_Stored_Filter_From_Product_Packages() {
		// Arrange
		using JsonDocument corpus = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(
			TestContext.CurrentContext.TestDirectory, "Command", "Filters", "Fixtures", "stored-esq-filters.json")));

		// Act
		IReadOnlyList<string> errors = EsqFilterShapeError.ToMessages(corpus.RootElement.EnumerateArray()
			.SelectMany(entry => EsqFilterReader.Read(entry.GetProperty("filter"), entry.GetProperty("source").GetString()!).ShapeErrors));

		// Assert
		errors.Should().BeEmpty(because: "filters the designer saved are buildable, so the check must not block them");
	}
}
