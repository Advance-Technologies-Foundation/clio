using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command.BusinessRules;
using Clio.Command.EntitySchemaDesigner;
using Clio.Command.Filters;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.Filters;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class WidgetFilterValidatorTests {

	private static readonly Guid PackageUId = Guid.Parse("11111111-2222-3333-4444-555555555555");

	private const string KeyedInLeafMembers = "\"leftExpression\": { \"expressionType\": 0, \"columnPath\": \"Name\" }, "
		+ "\"rightExpressions\": { \"c1\": { \"expressionType\": 2, \"parameter\": { \"dataValueType\": 1, \"value\": \"Acme\" } } }";

	private static string Body(string filterColumn, string rootSchemaName = "Account") =>
		"""
		define("UsrPage", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ {
			return {
				viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[
					{ "operation": "insert", "name": "Indicator", "values": { "type": "crt.IndicatorWidget", "config": { "data": { "providing": {
						"schemaName": "Account", "filters": { "filter": { "filterType": 6, "logicalOperation": 0, "rootSchemaName": "__ROOT__", "items": {
							"a": { "filterType": 2, "comparisonType": 2, "leftExpression": { "expressionType": 0, "columnPath": "__COLUMN__" } } } } } } } } } }
				]/**SCHEMA_VIEW_CONFIG_DIFF*/
			};
		});
		""".Replace("__COLUMN__", filterColumn).Replace("__ROOT__", rootSchemaName);

	private static string BodyWithTwoIndicators(string filterItems) =>
		"""
		define("UsrPage", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ {
			return {
				viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[
					{ "operation": "insert", "name": "First", "values": { "type": "crt.IndicatorWidget", "config": { "data": { "providing": {
						"schemaName": "Account", "filters": { "filter": { "filterType": 6, "items": { __ITEMS__ } } } } } } } },
					{ "operation": "insert", "name": "Second", "values": { "type": "crt.IndicatorWidget", "config": { "data": { "providing": {
						"schemaName": "Account", "filters": { "filter": { "filterType": 6, "items": { __ITEMS__ } } } } } } } }
				]/**SCHEMA_VIEW_CONFIG_DIFF*/
			};
		});
		""".Replace("__ITEMS__", filterItems);

	private static string PredefinedFilterBody(string rootMember, string leaves) =>
		"""
		define("UsrPage", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ {
			return {
				viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[]/**SCHEMA_VIEW_CONFIG_DIFF*/,
				viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[
					{ "operation": "merge", "path": ["attributes"], "values": { "Grid_PredefinedFilter": { "value": {
						"filterType": 6, "logicalOperation": 0, __ROOT__ "items": { __LEAVES__ } } } } }
				]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/
			};
		});
		""".Replace("__ROOT__", rootMember).Replace("__LEAVES__", leaves);

	private static WidgetFilterValidator CreateValidator() {
		IEntityBusinessRuleSchemaProvider schemas = Substitute.For<IEntityBusinessRuleSchemaProvider>();
		schemas.GetSchema("Account", PackageUId).Returns(new EntityDesignSchemaDto {
			Name = "Account",
			Columns = [
				new EntitySchemaColumnDto { UId = Guid.NewGuid(), Name = "Id", DataValueType = 0 },
				new EntitySchemaColumnDto { UId = Guid.NewGuid(), Name = "Name", DataValueType = 1 }
			]
		});
		return new WidgetFilterValidator(new EsqFilterSemanticValidatorFactory(schemas));
	}

	[Test]
	[Description("A broken filter the save introduces is an error; the same broken filter already stored unchanged on the page is only a warning.")]
	public void Validate_Should_Block_Only_Filters_The_Save_Changes() {
		// Arrange
		WidgetFilterValidator validator = CreateValidator();
		string broken = Body("Nmae");

		// Act
		PageWidgetFilterReport introduced = validator.Validate(broken, PackageUId, persistedBody: Body("Name"));
		PageWidgetFilterReport untouched = validator.Validate(broken, PackageUId, persistedBody: broken);

		// Assert
		introduced.Errors.Should().ContainSingle(because: "this save writes the misspelled column")
			.Which.Should().Contain("'Nmae' was not found on schema 'Account'");
		untouched.Errors.Should().BeEmpty(because: "a stale filter someone else left must not block an unrelated edit");
		untouched.Warnings.Should().ContainSingle(because: "the stale filter is still worth reporting")
			.Which.Should().StartWith("Already on the page", because: "the agent learns it did not cause the problem");
	}

	[Test]
	[Description("ENG-110748: an in filter whose rightExpressions is a keyed map blocks the save it introduces and only warns when the page already stores it unchanged.")]
	public void Validate_Should_Report_An_In_Filter_Without_An_Array_Of_Values() {
		// Arrange
		WidgetFilterValidator validator = CreateValidator();
		string broken = Body("Name").Replace(
			"\"filterType\": 2, \"comparisonType\": 2,",
			"\"filterType\": 4, \"comparisonType\": 3, \"rightExpressions\": { \"c1\": { \"expressionType\": 2, \"parameter\": { \"dataValueType\": 1, \"value\": \"Acme\" } } },");

		// Act
		PageWidgetFilterReport introduced = validator.Validate(broken, PackageUId, persistedBody: Body("Name"));
		PageWidgetFilterReport untouched = validator.Validate(broken, PackageUId, persistedBody: broken);

		// Assert
		introduced.Errors.Should().ContainSingle(because: "an in filter with a keyed map makes the metric show 0")
			.Which.Should().Be("Indicator.values.config.data.providing.filters.filter.items.a: an in filter (filterType 4) "
				+ "needs 'rightExpressions' as a non-empty array of expressions, got an object",
				because: "the error names the leaf and the shape that works");
		untouched.Errors.Should().BeEmpty(because: "a broken filter someone else left must not block an unrelated edit");
		untouched.Warnings.Should().ContainSingle(because: "the stored broken filter is still worth reporting")
			.Which.Should().StartWith("Already on the page", because: "the agent learns it did not cause the problem");
	}

	[Test]
	[Description("Without a package only the shape is checked: a misspelled column passes, a broken in filter is still an error.")]
	public void Validate_Should_Check_Only_The_Shape_Without_A_Package() {
		// Arrange
		IEntityBusinessRuleSchemaProvider schemas = Substitute.For<IEntityBusinessRuleSchemaProvider>();
		WidgetFilterValidator validator = new(new EsqFilterSemanticValidatorFactory(schemas));
		string broken = Body("Nmae").Replace(
			"\"filterType\": 2, \"comparisonType\": 2,",
			"\"filterType\": 4, \"comparisonType\": 3, \"rightExpressions\": [],");

		// Act
		PageWidgetFilterReport report = validator.Validate(broken, packageUId: null);

		// Assert
		report.Errors.Should().ContainSingle(because: "the shape needs no entity schema")
			.Which.Should().EndWith("got an empty array", because: "only the shape error is reported");
		schemas.DidNotReceiveWithAnyArgs().GetSchema(default!, default);
	}

	[Test]
	[Description("Broken leaves across all widget filters of a page are listed at most ten times, with one line counting the rest, so the save response does not grow with the number of widgets.")]
	public void Validate_Should_List_At_Most_Ten_Shape_Errors_Per_Page() {
		// Arrange
		WidgetFilterValidator validator = CreateValidator();
		string brokenLeaves = string.Join(", ", Enumerable.Range(1, 6).Select(index => $"\"L{index}\": {{ \"filterType\": 2 }}"));

		// Act
		PageWidgetFilterReport report = validator.Validate(BodyWithTwoIndicators(brokenLeaves), packageUId: null);

		// Assert
		report.Errors.Should().HaveCount(11, because: "twelve broken leaves in two widgets give ten listed errors and one count line");
		report.Errors[^1].Should().Be("2 more stored filters with a broken shape are not listed.",
			because: "the agent learns that more leaves need the same fix");
	}

	[Test]
	[Description("Broken leaves the page already stores unchanged are listed at most ten times as warnings, with one warning counting the rest, and block nothing.")]
	public void Validate_Should_List_At_Most_Ten_Unchanged_Shape_Warnings_Per_Page() {
		// Arrange
		WidgetFilterValidator validator = CreateValidator();
		string brokenLeaves = string.Join(", ", Enumerable.Range(1, 6).Select(index =>
			$"\"L{index}\": {{ \"filterType\": 4, \"comparisonType\": 3, {KeyedInLeafMembers} }}"));
		string body = BodyWithTwoIndicators(brokenLeaves);

		// Act
		PageWidgetFilterReport report = validator.Validate(body, packageUId: null, persistedBody: body);

		// Assert
		report.Errors.Should().BeEmpty(because: "broken leaves someone else left must not block an unrelated edit");
		report.Warnings.Should().HaveCount(11, because: "twelve broken leaves in two widgets give ten listed warnings and one count line");
		report.Warnings.Should().AllSatisfy(warning => warning.Should().StartWith("Already on the page, not changed by this save: ",
			because: "the agent learns it did not cause any of them"));
		report.Warnings[^1].Should().Be("Already on the page, not changed by this save: 2 more stored filters with a broken shape are not listed.",
			because: "the agent learns that more stored leaves have the same problem");
	}

	[Test]
	[Description("A new filter with both a misspelled column and an in filter with a keyed map reports both errors: the column error first, then the shape error.")]
	public void Validate_Should_Report_Column_And_Shape_Errors_Of_One_Filter() {
		// Arrange
		WidgetFilterValidator validator = CreateValidator();
		string body = Body("Nmae").Replace("\"a\": {",
			$"\"b\": {{ \"filterType\": 4, \"comparisonType\": 3, {KeyedInLeafMembers} }}, \"a\": {{");

		// Act
		PageWidgetFilterReport report = validator.Validate(body, PackageUId);

		// Assert
		report.Errors.Should().HaveCount(2, because: "the misspelled column and the keyed map are separate mistakes");
		report.Errors[0].Should().Contain("'Nmae' was not found on schema 'Account'",
			because: "column errors are reported as each filter is checked");
		report.Errors[1].Should().Be("Indicator.values.config.data.providing.filters.filter.items.b: an in filter (filterType 4) "
			+ "needs 'rightExpressions' as a non-empty array of expressions, got an object",
			because: "shape errors of the whole page are listed after the column errors, under one cap");
	}

	[Test]
	[Description("A filter whose rootSchemaName contradicts the data source's schemaName is skipped with a warning instead of being judged against either.")]
	public void Validate_Should_Skip_A_Filter_With_A_Conflicting_Root() {
		// Arrange
		WidgetFilterValidator validator = CreateValidator();

		// Act
		PageWidgetFilterReport report = validator.Validate(Body("Nmae", rootSchemaName: "Contact"), PackageUId);

		// Assert
		report.Errors.Should().BeEmpty(because: "with two candidate roots no verdict is certain");
		report.Warnings.Should().ContainSingle(because: "the agent is told the filter went unchecked")
			.Which.Should().Contain("differs from the data source's schemaName");
	}

	[Test]
	[Description("A broken column in a data-source attribute's aggregationConfig.filter blocks the save like a widget filter does.")]
	public void Validate_Should_Report_A_Broken_Aggregation_Filter() {
		// Arrange
		WidgetFilterValidator validator = CreateValidator();
		const string body = """
			define("UsrPage", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ {
				return {
					modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[
						{ "operation": "merge", "path": [], "values": { "dataSources": { "PDS": { "type": "crt.EntityDataSource", "config": {
							"entitySchemaName": "Contact", "attributes": { "AccountCount": { "path": "[Account:PrimaryContact].Id",
								"aggregationConfig": { "aggregationFunction": "count", "filter": { "filterType": 6, "logicalOperation": 0,
									"rootSchemaName": "Account", "items": { "a": { "filterType": 2, "comparisonType": 2,
										"leftExpression": { "expressionType": 0, "columnPath": "Nmae" } } } } } } } } } } } }
					]/**SCHEMA_MODEL_CONFIG_DIFF*/
				};
			});
			""";

		// Act
		PageWidgetFilterReport report = validator.Validate(body, PackageUId);
		PageWidgetFilterReport untouched = validator.Validate(body, PackageUId, persistedBody: body);

		// Assert
		report.Errors.Should().ContainSingle(because: "the aggregation sub-query would fail on the misspelled column")
			.Which.Should().Contain("modelConfigDiff[0].values.dataSources.PDS.config.attributes.AccountCount.aggregationConfig.filter")
			.And.Contain("'Nmae' was not found on schema 'Account'");
		untouched.Errors.Should().BeEmpty(because: "an aggregation filter the page already stores unchanged must not block an unrelated edit either");
		untouched.Warnings.Should().ContainSingle().Which.Should().StartWith("Already on the page");
	}

	[Test]
	[Description("A model-diff merge that changes only one value of an inherited aggregation filter does not block the save.")]
	public void Validate_Should_Accept_A_Merge_That_Changes_Part_Of_An_Inherited_Filter() {
		// Arrange
		WidgetFilterValidator validator = CreateValidator();
		const string body = """
			define("UsrPage", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ {
				return {
					modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[
						{ "operation": "merge", "path": ["dataSources", "PDS", "config", "attributes"], "values": { "AccountCount": {
							"aggregationConfig": { "filter": { "items": { "a": { "rightExpression": {
								"expressionType": 2, "parameter": { "dataValueType": 1, "value": "Acme" } } } } } } } } }
					]/**SCHEMA_MODEL_CONFIG_DIFF*/
				};
			});
			""";

		// Act
		PageWidgetFilterReport report = validator.Validate(body, PackageUId);

		// Assert
		report.Errors.Should().BeEmpty(because: "the page merges the value into the filter it inherits, so the result is whole");
	}

	[Test]
	[Description("A view-config diff that is not JSON yields a warning that nothing was checked.")]
	public void Validate_Should_Warn_When_The_Diff_Cannot_Be_Read() {
		// Arrange
		WidgetFilterValidator validator = CreateValidator();
		const string body = "define(\"UsrPage\", [], function() { return { viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[ { broken /**SCHEMA_VIEW_CONFIG_DIFF*/ }; });";

		// Act
		PageWidgetFilterReport report = validator.Validate(body, PackageUId);

		// Assert
		report.Errors.Should().BeEmpty(because: "the syntax gates own the verdict on a broken body");
		report.Warnings.Should().ContainSingle(because: "silently checking nothing would read as a pass")
			.Which.Should().Contain("not readable JSON");
	}

	[Test]
	[Description("A list's predefined filter is checked like a widget filter: an in filter with a keyed map there blocks the save and names the filter's path.")]
	public void Validate_Should_Reject_A_Keyed_In_Filter_In_A_List_Predefined_Filter() {
		// Arrange
		WidgetFilterValidator validator = CreateValidator();
		string body = PredefinedFilterBody("\"rootSchemaName\": \"Account\",",
			$"\"Leaf\": {{ \"filterType\": 4, \"comparisonType\": 3, {KeyedInLeafMembers} }}");

		// Act
		PageWidgetFilterReport report = validator.Validate(body, PackageUId);

		// Assert
		report.Errors.Should().Equal(
			["viewModelConfigDiff[0].values.Grid_PredefinedFilter.value.items.Leaf: an in filter (filterType 4) needs "
				+ "'rightExpressions' as a non-empty array of expressions, got an object"],
			because: "the list sends the filter to the server as is, and the server cannot build a keyed map");
	}

	[Test]
	[Description("A list's predefined filter with a rootSchemaName has its columns checked against that schema.")]
	public void Validate_Should_Check_The_Columns_Of_A_List_Predefined_Filter() {
		// Arrange
		WidgetFilterValidator validator = CreateValidator();
		string body = PredefinedFilterBody("\"rootSchemaName\": \"Account\",",
			"\"Leaf\": { \"filterType\": 2, \"comparisonType\": 2, \"leftExpression\": { \"expressionType\": 0, \"columnPath\": \"Nmae\" } }");

		// Act
		PageWidgetFilterReport report = validator.Validate(body, PackageUId);

		// Assert
		report.Errors.Should().ContainSingle(because: "the misspelled column is the only mistake")
			.Which.Should().Contain("'Nmae' was not found on schema 'Account'", because: "the group names the schema it runs against");
	}

	[TestCase("", TestName = "Group without rootSchemaName")]
	[TestCase("\"rootSchemaName\": \"\",", TestName = "Group with a blank rootSchemaName")]
	[Description("A filter group that names no schema has only its shape checked, so a column cannot be judged against a guessed schema.")]
	public void Validate_Should_Check_Only_The_Shape_Of_A_Filter_Group_Without_A_Root(string rootMember) {
		// Arrange
		WidgetFilterValidator validator = CreateValidator();
		string body = PredefinedFilterBody(rootMember,
			"\"Column\": { \"filterType\": 2, \"comparisonType\": 2, \"leftExpression\": { \"expressionType\": 0, \"columnPath\": \"Nmae\" } }, "
			+ $"\"Keyed\": {{ \"filterType\": 4, \"comparisonType\": 3, {KeyedInLeafMembers} }}");

		// Act
		PageWidgetFilterReport report = validator.Validate(body, PackageUId);

		// Assert
		report.Errors.Should().ContainSingle(because: "only the keyed map is a mistake the shape shows")
			.Which.Should().StartWith("viewModelConfigDiff[0].values.Grid_PredefinedFilter.value.items.Keyed:",
				because: "the error names the leaf to fix");
		report.Warnings.Should().BeEmpty(because: "a group that names no schema has no schema to conflict with");
	}
}
