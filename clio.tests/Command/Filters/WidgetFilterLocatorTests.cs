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
public sealed class WidgetFilterLocatorTests {

	[Test]
	[Description("Chart series, indicator and funnel filters are found in inserts and merges, each with the schema it runs against.")]
	public void Locate_Should_Find_Every_Widget_Filter_With_Its_Root_Schema() {
		// Arrange
		const string body = """
			define("UsrPage", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ {
				return {
					viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[
						{ "operation": "insert", "name": "Chart", "values": { "type": "crt.ChartWidget", "config": { "series": [
							{ "data": { "providing": { "schemaName": "Account", "filters": { "filter": { "filterType": 6, "items": {} }, "filterAttributes": [] } } } } ] } } },
						{ "operation": "merge", "name": "Indicator", "values": { "config": { "data": { "providing": {
							"filters": { "filter": { "filterType": 6, "rootSchemaName": "Contact", "items": {} } } } } } } },
						{ "operation": "insert", "name": "Funnel", "values": { "config": { "entities": [
							{ "schemaName": "Opportunity", "filters": { "filterType": 6, "items": {} } } ] } } },
						{ "operation": "merge", "name": "NoRoot", "values": { "config": { "data": { "providing": {
							"filters": { "filter": { "filterType": 6, "items": {} } } } } } } }
					]/**SCHEMA_VIEW_CONFIG_DIFF*/
				};
			});
			""";

		// Act
		IReadOnlyList<PageWidgetFilter>? filters = WidgetFilterLocator.Locate(body);

		// Assert
		filters!.Select(filter => (filter.Path, filter.RootSchemaName)).Should().Equal(
			[
				("Chart.values.config.series[0].data.providing.filters.filter", "Account"),
				("Indicator.values.config.data.providing.filters.filter", "Contact"),
				("Funnel.values.config.entities[0].filters", "Opportunity"),
				("NoRoot.values.config.data.providing.filters.filter", null)
			],
			because: "a merge without schemaName falls back to the group's rootSchemaName, and a filter with neither is still found for its shape");
	}

	[Test]
	[Description("aggregationConfig filters of data-source and page attributes are found in the model-config diffs and run against the group's rootSchemaName.")]
	public void Locate_Should_Find_Aggregation_Filters_In_Model_Config_Diffs() {
		// Arrange
		const string body = """
			define("UsrPage", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ {
				return {
					viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[
						{ "operation": "merge", "name": "Indicator", "values": { "config": { "data": { "providing": {
							"schemaName": "Contact", "filters": { "filter": { "filterType": 6, "items": {} } } } } } } }
					]/**SCHEMA_VIEW_CONFIG_DIFF*/,
					viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[
						{ "operation": "merge", "path": ["attributes"], "values": { "OpenCases": { "modelConfig": { "path": "PDS.Id",
							"aggregationConfig": { "aggregationFunction": "count", "filter": { "filterType": 6, "rootSchemaName": "Case", "items": {} } } } } } }
					]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/,
					modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[
						{ "operation": "merge", "path": [], "values": { "dataSources": { "PDS": { "type": "crt.EntityDataSource", "config": {
							"entitySchemaName": "Account", "attributes": {
								"Emails": { "path": "[Activity:Owner].Id", "aggregationConfig": { "aggregationFunction": "count",
									"filter": { "filterType": 6, "rootSchemaName": "Activity", "items": {} } } },
								"NoRoot": { "path": "[Activity:Owner].Id", "aggregationConfig": { "aggregationFunction": "count",
									"filter": { "filterType": 6, "items": {} } } } } } } } } }
					]/**SCHEMA_MODEL_CONFIG_DIFF*/
				};
			});
			""";

		// Act
		IReadOnlyList<PageWidgetFilter>? filters = WidgetFilterLocator.Locate(body);

		// Assert
		filters!.Select(filter => (filter.Path, filter.RootSchemaName)).Should().Equal(
			[
				("Indicator.values.config.data.providing.filters.filter", "Contact"),
				("viewModelConfigDiff[0].values.OpenCases.modelConfig.aggregationConfig.filter", "Case"),
				("modelConfigDiff[0].values.dataSources.PDS.config.attributes.Emails.aggregationConfig.filter", "Activity"),
				("modelConfigDiff[0].values.dataSources.PDS.config.attributes.NoRoot.aggregationConfig.filter", null)
			],
			because: "the aggregation sub-query runs on the group's rootSchemaName, so a group without one is found for its shape but not judged against the data source");
	}

	[Test]
	[Description("A model-config diff that is not JSON hides only its own filters, not the widget filters of the view-config diff.")]
	public void Locate_Should_Keep_Widget_Filters_When_A_Model_Config_Diff_Cannot_Be_Read() {
		// Arrange
		const string body = """
			define("UsrPage", [], function() { return {
				viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[ { "operation": "merge", "name": "Indicator", "values": { "config": { "data": { "providing": {
					"schemaName": "Contact", "filters": { "filter": { "filterType": 6, "items": {} } } } } } } } ]/**SCHEMA_VIEW_CONFIG_DIFF*/,
				modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[ { broken /**SCHEMA_MODEL_CONFIG_DIFF*/
			}; });
			""";

		// Act
		IReadOnlyList<PageWidgetFilter>? filters = WidgetFilterLocator.Locate(body);

		// Assert
		filters.Should().ContainSingle(because: "an unreadable model diff must not turn the whole check into 'nothing was checked'")
			.Which.Path.Should().Be("Indicator.values.config.data.providing.filters.filter");
	}

	[Test]
	[Description("A view-config diff that is not JSON is reported as unreadable (null), not as a page without filters.")]
	public void Locate_Should_Return_Nothing_For_A_Body_It_Cannot_Read() {
		// Arrange
		const string body = "define(\"UsrPage\", [], function() { return { viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[ { broken /**SCHEMA_VIEW_CONFIG_DIFF*/ }; });";

		// Act
		IReadOnlyList<PageWidgetFilter>? filters = WidgetFilterLocator.Locate(body);

		// Assert
		filters.Should().BeNull(because: "the caller turns an unreadable diff into a warning instead of silently checking nothing");
	}

	private static string ViewModelBody(string attributes) =>
		"""
		define("UsrPage", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ {
			return {
				viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/,
				viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[
					{ "operation": "merge", "path": ["attributes"], "values": { __ATTRIBUTES__ } }
				]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/
			};
		});
		""".Replace("__ATTRIBUTES__", attributes);

	[Test]
	[Description("A filter group of the platform's IFilterGroup type outside the widget slots, such as a list's _PredefinedFilter value, is found with its own path and rootSchemaName.")]
	public void Locate_Should_Find_A_List_Predefined_Filter() {
		// Arrange
		string body = ViewModelBody("""
			"Grid_PredefinedFilter": { "value": { "filterType": 6, "logicalOperation": 0, "rootSchemaName": "Contact", "items": {} } }
			""");

		// Act
		IReadOnlyList<PageWidgetFilter>? filters = WidgetFilterLocator.Locate(body);

		// Assert
		filters!.Select(filter => (filter.Path, filter.RootSchemaName)).Should().Equal(
			[("viewModelConfigDiff[0].values.Grid_PredefinedFilter.value", "Contact")],
			because: "the list sends its predefined filter to the server as is, like a widget filter");
	}

	[TestCase("""{ "filterType": 6, "rootSchemaName": "Contact", "items": {} }""", TestName = "Group without logicalOperation")]
	[TestCase("""{ "filterType": "custom", "logicalOperation": 0, "items": {} }""", TestName = "Quick filter style filterType")]
	[TestCase("""{ "filterType": 6, "logicalOperation": 0, "items": [] }""", TestName = "Group whose items is an array")]
	[Description("Outside the widget slots only an object with all required IFilterGroup members is a filter group, so another component's look-alike config is left alone.")]
	public void Locate_Should_Skip_An_Object_That_Is_Not_A_Filter_Group_Outside_The_Slots(string value) {
		// Arrange
		string body = ViewModelBody($$"""
			"Probe": { "value": {{value}} }
			""");

		// Act
		IReadOnlyList<PageWidgetFilter>? filters = WidgetFilterLocator.Locate(body);

		// Assert
		filters.Should().BeEmpty(because: "nothing tells it is a filter, so checking it could block a save of a config that is not one");
	}

	[Test]
	[Description("A filter group without rootSchemaName is still found, with no root, so its shape is checked but its columns are not.")]
	public void Locate_Should_Find_A_Filter_Group_Without_A_Root() {
		// Arrange
		string body = ViewModelBody("""
			"Grid_PredefinedFilter": { "value": { "filterType": 6, "logicalOperation": 0, "items": {} } }
			""");

		// Act
		IReadOnlyList<PageWidgetFilter>? filters = WidgetFilterLocator.Locate(body);

		// Assert
		filters.Should().ContainSingle(because: "a broken leaf there fails on the server all the same")
			.Which.RootSchemaName.Should().BeNull(because: "no schema is named to check the columns against");
	}

	[Test]
	[Description("A group nested in a found group, directly or as an exists filter's subFilters, is not reported on its own.")]
	public void Locate_Should_Report_A_Nested_Group_Once() {
		// Arrange
		string body = ViewModelBody("""
			"Grid_PredefinedFilter": { "value": { "filterType": 6, "logicalOperation": 0, "rootSchemaName": "Contact", "items": {
				"inner": { "filterType": 6, "logicalOperation": 1, "items": {} },
				"exists": { "filterType": 5, "leftExpression": { "expressionType": 0, "columnPath": "[Activity:Contact].Id" },
					"subFilters": { "filterType": 6, "logicalOperation": 0, "rootSchemaName": "Activity", "items": {} } }
			} } }
			""");

		// Act
		IReadOnlyList<PageWidgetFilter>? filters = WidgetFilterLocator.Locate(body);

		// Assert
		filters.Should().ContainSingle(because: "the reader walks nested groups, so reporting them again would list each broken leaf twice")
			.Which.Path.Should().Be("viewModelConfigDiff[0].values.Grid_PredefinedFilter.value",
				because: "the outer group is the one the list sends");
	}

	[Test]
	[Description("A widget slot keeps accepting a group without logicalOperation, and a full group in a slot is reported once, under the slot's path.")]
	public void Locate_Should_Keep_The_Widget_Slots_As_They_Were() {
		// Arrange
		const string body = """
			define("UsrPage", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ {
				return {
					viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[
						{ "operation": "insert", "name": "Short", "values": { "config": { "data": { "providing": {
							"schemaName": "Account", "filters": { "filter": { "filterType": 6, "items": {} } } } } } } },
						{ "operation": "insert", "name": "Full", "values": { "config": { "data": { "providing": {
							"schemaName": "Account", "filters": { "filter": { "filterType": 6, "logicalOperation": 0, "rootSchemaName": "Account", "items": {} } } } } } } },
						{ "operation": "insert", "name": "FullNoRoot", "values": { "config": { "data": { "providing": {
							"filters": { "filter": { "filterType": 6, "logicalOperation": 0, "items": {} } } } } } } }
					]/**SCHEMA_VIEW_CONFIG_DIFF*/
				};
			});
			""";

		// Act
		IReadOnlyList<PageWidgetFilter>? filters = WidgetFilterLocator.Locate(body);

		// Assert
		filters!.Select(filter => (filter.Path, filter.RootSchemaName)).Should().Equal(
			[
				("Short.values.config.data.providing.filters.filter", "Account"),
				("Full.values.config.data.providing.filters.filter", "Account"),
				("FullNoRoot.values.config.data.providing.filters.filter", null)
			],
			because: "a slot checks what it holds, and a group it cannot root is still shape-checked");
	}

	[Test]
	[Description("Only a merge of the view-model and model diffs is partial: it is applied deep over the inherited filter, while an insert there and a view-config merge write the whole value.")]
	public void Locate_Should_Mark_Only_Model_Config_Merges_As_Partial() {
		// Arrange
		const string attribute = "{ \"Emails\": { \"aggregationConfig\": { \"filter\": { \"items\": {} } } } }";
		const string body = "define(\"UsrPage\", [], function() { return { "
			+ "viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[{ \"operation\": \"merge\", \"name\": \"Table\", \"values\": " + attribute + " }]/**SCHEMA_VIEW_CONFIG_DIFF*/, "
			+ "viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[{ \"operation\": \"merge\", \"path\": [\"attributes\"], \"values\": " + attribute + " }]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, "
			+ "modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[{ \"operation\": \"insert\", \"path\": [], \"values\": " + attribute + " }]/**SCHEMA_MODEL_CONFIG_DIFF*/ }; });";

		// Act
		IReadOnlyList<PageWidgetFilter>? filters = WidgetFilterLocator.Locate(body);

		// Assert
		filters!.Select(filter => (filter.Path, filter.IsPartial)).Should().Equal(
			[
				("Table.values.Emails.aggregationConfig.filter", false),
				("viewModelConfigDiff[0].values.Emails.aggregationConfig.filter", true),
				("modelConfigDiff[0].values.Emails.aggregationConfig.filter", false)
			],
			because: "only a deep merge leaves the members it does not name as the page inherits them");
	}

	[Test]
	[Description("A page that stores its whole view model and model instead of diffs has its filter groups found there too.")]
	public void Locate_Should_Find_Filter_Groups_In_A_Whole_Model_Config() {
		// Arrange
		const string body = """
			define("UsrPage", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ {
				return {
					viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/,
					viewModelConfig: /**SCHEMA_VIEW_MODEL_CONFIG*/{ "attributes": {
						"Grid_PredefinedFilter": { "value": { "filterType": 6, "logicalOperation": 0, "rootSchemaName": "Contact", "items": {} } } } }/**SCHEMA_VIEW_MODEL_CONFIG*/,
					modelConfig: /**SCHEMA_MODEL_CONFIG*/{ "dataSources": { "PDS": { "config": { "attributes": {
						"Emails": { "aggregationConfig": { "filter": { "filterType": 6, "rootSchemaName": "Activity", "items": {} } } } } } } } }/**SCHEMA_MODEL_CONFIG*/
				};
			});
			""";

		// Act
		IReadOnlyList<PageWidgetFilter>? filters = WidgetFilterLocator.Locate(body);

		// Assert
		filters!.Select(filter => (filter.Path, filter.RootSchemaName)).Should().Equal(
			[
				("viewModelConfig.attributes.Grid_PredefinedFilter.value", "Contact"),
				("modelConfig.dataSources.PDS.config.attributes.Emails.aggregationConfig.filter", "Activity")
			],
			because: "the server sends a list's predefined filter as is, whichever section of the page holds it");
	}

	[Test]
	[Description("Every real stored filter, placed as a view-model attribute value, is found as a filter group: all have the required IFilterGroup members.")]
	public void Locate_Should_Find_Every_Stored_Filter_From_Product_Packages() {
		// Arrange
		using JsonDocument corpus = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(
			TestContext.CurrentContext.TestDirectory, "Command", "Filters", "Fixtures", "stored-esq-filters.json")));
		JsonElement[] entries = [.. corpus.RootElement.EnumerateArray()];
		string body = ViewModelBody(string.Join(", ", entries.Select((entry, index) =>
			$"\"Filter{index}_PredefinedFilter\": {{ \"value\": {entry.GetProperty("filter").GetRawText()} }}")));

		// Act
		IReadOnlyList<PageWidgetFilter>? filters = WidgetFilterLocator.Locate(body);

		// Assert
		filters!.Select(filter => filter.Path).Should().Equal(
			entries.Select((_, index) => $"viewModelConfigDiff[0].values.Filter{index}_PredefinedFilter.value"),
			because: "a filter the designer saved anywhere in a page is a full filter group");
	}
}
