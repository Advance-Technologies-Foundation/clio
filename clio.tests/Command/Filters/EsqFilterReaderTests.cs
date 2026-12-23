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

	private static string InGroup(string leaf) =>
		"{ \"filterType\": 6, \"logicalOperation\": 0, \"items\": { \"Leaf\": " + leaf + " } }";

	private static IReadOnlyList<string> ReadShapeErrors(string group) {
		using JsonDocument document = JsonDocument.Parse(group);
		return EsqFilterShapeError.ToCappedMessages(EsqFilterReader.Read(document.RootElement, "filter").ShapeErrors);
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
		string group = InGroup(leaf);

		// Act
		IReadOnlyList<string> errors = ReadShapeErrors(group);

		// Assert
		errors.Should().ContainSingle(because: "the runtime cannot build this filter, though the page saves")
			.Which.Should().Be($"filter.items.Leaf: an in filter (filterType 4) needs 'rightExpressions' as a non-empty array of expressions, got {got}",
				because: "the error names the leaf and the shape that works");
	}

	[Test]
	[Description("An in filter with no rightExpressions member at all is reported.")]
	public void Read_Should_Report_An_In_Filter_Without_Values() {
		// Arrange
		string leaf = "{ \"filterType\": 4, \"comparisonType\": 3, " + Left + " }";
		string group = InGroup(leaf);

		// Act
		IReadOnlyList<string> errors = ReadShapeErrors(group);

		// Assert
		errors.Should().ContainSingle(because: "the runtime cannot build an in filter without rightExpressions")
			.Which.Should().EndWith("got none", because: "the agent learns the member is absent");
	}

	[Test]
	[Description("An in filter with an array of values passes.")]
	public void Read_Should_Accept_An_In_Filter_With_An_Array_Of_Values() {
		// Arrange
		string leaf = "{ \"filterType\": 4, \"comparisonType\": 3, " + Left + ", \"rightExpressions\": [" + Parameter + "] }";
		string group = InGroup(leaf);

		// Act
		IReadOnlyList<string> errors = ReadShapeErrors(group);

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
	[TestCase("{ \"comparisonType\": 3, " + Left + ", \"rightExpression\": " + Parameter + " }",
		"a filter needs a 'filterType', got none", TestName = "Filter without a filterType")]
	[TestCase("{ \"filterType\": 9, \"comparisonType\": 3, " + Left + ", \"rightExpression\": " + Parameter + " }",
		"a filter needs 'filterType' as a filter kind from 1 to 7, got 9", TestName = "Filter of an unknown kind")]
	[TestCase("null", "a filter needs to be an object, got null", TestName = "Filter that is not an object")]
	[TestCase("{ \"filterType\": 5, \"comparisonType\": 15, " + Left + ", \"subFilters\": [] }",
		"'subFilters' needs to be a filter group, got an empty array", TestName = "Exists filter with subFilters that is not a group")]
	[Description("Every node the runtime cannot build is reported: a leaf that lacks an expression its filterType needs, a group whose items are not a map, an item that is not an object, a filter with no filterType or an unknown one, and subFilters that is not a group.")]
	public void Read_Should_Report_A_Node_The_Runtime_Cannot_Build(string filter, string expected) {
		// Arrange
		string group = InGroup(filter);

		// Act
		IReadOnlyList<string> errors = ReadShapeErrors(group);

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
		string group = InGroup(leaf);

		// Act
		IReadOnlyList<string> errors = ReadShapeErrors(group);

		// Assert
		errors.Should().ContainSingle(because: "the runtime builds an exists filter's subFilters too")
			.Which.Should().StartWith("filter.items.Leaf.subFilters.items.Inner: ", because: "the path leads to the inner leaf");
	}

	[Test]
	[Description("A broken leaf inside the subFilters of a sub-query expression is reported at its own path.")]
	public void Read_Should_Check_The_SubFilters_Of_A_SubQuery_Expression() {
		// Arrange
		string leaf = "{ \"filterType\": 1, \"comparisonType\": 7, \"leftExpression\": { \"expressionType\": 3, "
			+ "\"columnPath\": \"[Activity:Account].Id\", \"functionType\": 2, \"aggregationType\": 1, \"subFilters\": { "
			+ "\"filterType\": 6, \"items\": { \"Inner\": { \"filterType\": 4, " + Left + " } } } }, \"rightExpression\": " + Parameter + " }";
		string group = InGroup(leaf);

		// Act
		IReadOnlyList<string> errors = ReadShapeErrors(group);

		// Assert
		errors.Should().ContainSingle(because: "the runtime builds a sub-query's subFilters too")
			.Which.Should().StartWith("filter.items.Leaf.leftExpression.subFilters.items.Inner: ",
				because: "the path leads to the inner leaf");
	}

	[Test]
	[Description("At most ten broken leaves are listed; one more line counts the rest, so the response does not grow with the body.")]
	public void Read_Should_List_At_Most_Ten_Errors() {
		// Arrange
		string items = string.Join(", ", Enumerable.Range(1, 12).Select(index => $"\"L{index}\": {{ \"filterType\": 2 }}"));
		string group = "{ \"filterType\": 6, \"items\": { " + items + " } }";

		// Act
		IReadOnlyList<string> errors = ReadShapeErrors(group);

		// Assert
		errors.Should().HaveCount(11, because: "ten leaves are listed and one line counts the rest");
		errors[^1].Should().Be("2 more stored filters with a broken shape are not listed.",
			because: "the agent learns that more leaves need the same fix");
	}

	[TestCase("{ \"filterType\": 4, \"isEnabled\": false, " + Left + ", \"rightExpressions\": {} }",
		TestName = "Disabled leaf")]
	[TestCase("{ \"filterType\": 4, \"isEnabled\": \"false\", " + Left + ", \"rightExpressions\": {} }",
		TestName = "Leaf disabled with text")]
	[TestCase("{ \"filterType\": 4, \"isEnabled\": 0, " + Left + ", \"rightExpressions\": {} }",
		TestName = "Leaf disabled with 0")]
	[TestCase("{ \"filterType\": 5, \"comparisonType\": 15, " + Left + ", \"subFilters\": { \"filterType\": 6, \"isEnabled\": false, "
		+ "\"items\": { \"Inner\": { \"filterType\": 4, " + Left + ", \"rightExpressions\": [] } } } }",
		TestName = "Disabled subFilters group")]
	[Description("A disabled leaf or group is not checked: the server skips it, and its binder may read isEnabled written as text or 0 as false.")]
	public void Read_Should_Skip_What_Is_Disabled(string filter) {
		// Arrange
		string group = InGroup(filter);

		// Act
		IReadOnlyList<string> errors = ReadShapeErrors(group);

		// Assert
		errors.Should().BeEmpty(because: "a disabled filter cannot change the widget's number");
	}

	[TestCase("{ \"filterType\": 1, \"comparisonType\": 3, " + Left + ", \"rightExpression\": " + Parameter + ", \"subFilters\": {} }",
		TestName = "Compare filter with stray subFilters")]
	[TestCase("{ \"filterType\": 2, \"comparisonType\": 1, \"leftExpression\": { \"expressionType\": 0, \"columnPath\": \"Priority\", "
		+ "\"subFilters\": {} } }", TestName = "Column expression with stray subFilters")]
	[Description("subFilters the runtime does not read - next to a compare filter or on a column expression - are not checked.")]
	public void Read_Should_Ignore_SubFilters_The_Runtime_Does_Not_Read(string filter) {
		// Arrange
		string group = InGroup(filter);

		// Act
		IReadOnlyList<string> errors = ReadShapeErrors(group);

		// Assert
		errors.Should().BeEmpty(because: "only an exists filter and a sub-query build their subFilters");
	}

	[TestCase("\"4\"", TestName = "filterType written as text")]
	[TestCase("4.0", TestName = "filterType written as a decimal")]
	[Description("A filterType that is not a whole JSON number is not reported: the server's binder may still read it as a kind.")]
	public void Read_Should_Not_Report_A_FilterType_The_Server_May_Still_Read(string filterType) {
		// Arrange
		string group = InGroup(
			"{ \"filterType\": " + filterType + ", \"comparisonType\": 3, " + Left + ", \"rightExpression\": " + Parameter + " }");

		// Act
		IReadOnlyList<string> errors = ReadShapeErrors(group);

		// Assert
		errors.Should().BeEmpty(because: "refusing a filter the server may build would block a working page");
	}

	[Test]
	[Description("Members are read in any case, as the server's binder may read them, so a broken filter written in another case is still reported for what it is.")]
	public void Read_Should_Read_Members_In_Any_Case() {
		// Arrange
		string leaf = "{ \"FilterType\": 4, \"ComparisonType\": 3, \"LeftExpression\": { \"expressionType\": 0, \"columnPath\": \"Priority\" }, "
			+ "\"RightExpressions\": {} }";
		string group = InGroup(leaf);

		// Act
		IReadOnlyList<string> errors = ReadShapeErrors(group);

		// Assert
		errors.Should().ContainSingle(because: "the keyed map is read through the capitalized member names")
			.Which.Should().Be("filter.items.Leaf: an in filter (filterType 4) needs 'rightExpressions' as a non-empty array of expressions, got an object",
				because: "FilterType and RightExpressions are the same members as filterType and rightExpressions");
	}

	[Test]
	[Description("A working filter whose members are written in another case is not refused for its casing.")]
	public void Read_Should_Accept_A_Working_Filter_With_Members_In_Another_Case() {
		// Arrange
		string leaf = "{ \"FilterType\": 4, \"ComparisonType\": 3, \"LeftExpression\": { \"expressionType\": 0, \"columnPath\": \"Priority\" }, "
			+ "\"RightExpressions\": [" + Parameter + "] }";
		string group = InGroup(leaf);

		// Act
		IReadOnlyList<string> errors = ReadShapeErrors(group);

		// Assert
		errors.Should().BeEmpty(because: "the server gets the stored filter as is, and the casing of a member does not decide whether it builds");
	}

	[TestCase("{ \"filterType\": 2, \"comparisonType\": 1, \"leftExpression\": { \"columnPath\": \"Priority\" } }",
		TestName = "Expression without expressionType")]
	[TestCase("{ \"filterType\": 2, \"comparisonType\": 1, \"leftExpression\": { \"expressionType\": \"0\", \"columnPath\": \"Priority\" } }",
		TestName = "Expression with expressionType written as text")]
	[TestCase("{ \"filterType\": 4, \"comparisonType\": 3, " + Left + ", \"rightExpressions\": [{ \"expressionType\": \"2\", \"parameter\": { \"value\": 1 } }] }",
		TestName = "In filter value with expressionType written as text")]
	[Description("A required expression is only required to be an object: an expressionType that is missing or written as text is not refused, since the server's binder may still read it.")]
	public void Read_Should_Not_Refuse_An_Expression_The_Server_May_Read(string filter) {
		// Arrange
		string group = InGroup(filter);

		// Act
		IReadOnlyList<string> errors = ReadShapeErrors(group);

		// Assert
		errors.Should().BeEmpty(because: "refusing a filter the server may build would block a working page");
	}

	[TestCase("{ \"rightExpression\": " + Parameter + " }", TestName = "Partial leaf with only the new value")]
	[TestCase("{ \"filterType\": 1, \"rightExpression\": " + Parameter + " }", TestName = "Partial compare filter without its left expression")]
	[TestCase("{ \"filterType\": 4, " + Left + " }", TestName = "Partial in filter without its values")]
	[TestCase("{ \"filterType\": 6, \"logicalOperation\": 1 }", TestName = "Partial nested group without items")]
	[Description("A partial group, which a deep merge applies over the filter the page inherits, may leave members out.")]
	public void Read_Should_Not_Report_A_Missing_Member_Of_A_Partial_Group(string leaf) {
		// Arrange
		using JsonDocument document = JsonDocument.Parse("{ \"items\": { \"Leaf\": " + leaf + " } }");

		// Act
		EsqFilterRead partial = EsqFilterReader.Read(document.RootElement, "filter", isPartial: true);
		EsqFilterRead whole = EsqFilterReader.Read(document.RootElement, "filter");

		// Assert
		partial.ShapeErrors.Should().BeEmpty(because: "the page inherits the members the merge leaves out");
		whole.ShapeErrors.Should().ContainSingle(because: "nothing supplies the missing member of a whole filter");
	}

	[TestCase("{ \"filterType\": 4, \"rightExpressions\": { \"c1\": " + Parameter + " } }", TestName = "Partial in filter with a keyed map of values")]
	[TestCase("{ \"filterType\": null }", TestName = "Partial leaf that clears its filterType")]
	[TestCase("{ \"filterType\": 1, \"rightExpression\": null }", TestName = "Partial compare filter that clears its value")]
	[TestCase("{ \"filterType\": 6, \"items\": [] }", TestName = "Partial nested group with an array of items")]
	[Description("A member that a partial group does set replaces the inherited one, so a wrong kind of value is still reported.")]
	public void Read_Should_Report_A_Broken_Member_Of_A_Partial_Group(string leaf) {
		// Arrange
		using JsonDocument document = JsonDocument.Parse("{ \"items\": { \"Leaf\": " + leaf + " } }");

		// Act
		EsqFilterRead partial = EsqFilterReader.Read(document.RootElement, "filter", isPartial: true);

		// Assert
		partial.ShapeErrors.Should().ContainSingle(because: "the merged filter would hold the broken value");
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
		IReadOnlyList<string> errors = EsqFilterShapeError.ToCappedMessages(corpus.RootElement.EnumerateArray()
			.SelectMany(entry => EsqFilterReader.Read(entry.GetProperty("filter"), entry.GetProperty("source").GetString()!).ShapeErrors));

		// Assert
		errors.Should().BeEmpty(because: "filters the designer saved are buildable, so the check must not block them");
	}
}
