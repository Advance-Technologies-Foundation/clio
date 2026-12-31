using Clio.Command;
using FluentAssertions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class SchemaValidationServiceComboBoxListTests {

	private const string Control = "\"UsrReason\":{\"modelConfig\":{\"path\":\"PageParameters.Reason\"}}";
	private const string OwnList = "\"UsrReasonItems\":{\"isCollection\":true,\"modelConfig\":{\"path\":\"UsrReasonDS\"}}";
	private const string PlatformList = "\"UsrReason_List\":{\"isCollection\":true,\"modelConfig\":"
		+ "{\"filterAttributes\":[{\"name\":\"UsrReasonFilter\",\"loadOnChange\":true}]}}";

	private const string StaticList = "\"UsrReasonItems\":{\"value\":[{\"value\":\"a\",\"displayValue\":\"A\"}]}";
	private const string PlainComboBox =
		"{\"type\":\"crt.ComboBox\",\"label\":\"$Resources.Strings.UsrReason\",\"control\":\"$UsrReason\"}";

	private static SchemaValidationResult Validate(string attributes, string items, string type = "crt.ComboBox",
		string otherEntries = "", string binding = "control") =>
		SchemaValidationService.ValidateInsertedFieldSelfConsistency(
			"define(\"UsrTest_Page\", /**SCHEMA_DEPS*/[]/**SCHEMA_DEPS*/, "
			+ "function/**SCHEMA_ARGS*/()/**SCHEMA_ARGS*/ { return { "
			+ "viewConfigDiff: /**SCHEMA_VIEW_CONFIG_DIFF*/[{\"operation\":\"insert\",\"name\":\"Reason\",\"values\":"
			+ "{\"type\":\"" + type + "\",\"label\":\"$Resources.Strings.UsrReason\",\"" + binding + "\":\"$UsrReason\"" + items
			+ "}}" + otherEntries + "]/**SCHEMA_VIEW_CONFIG_DIFF*/, "
			+ "viewModelConfigDiff: /**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/[{\"operation\":\"merge\",\"path\":[],\"values\":"
			+ "{\"attributes\":{" + attributes + "}}}]/**SCHEMA_VIEW_MODEL_CONFIG_DIFF*/, "
			+ "modelConfigDiff: /**SCHEMA_MODEL_CONFIG_DIFF*/[]/**SCHEMA_MODEL_CONFIG_DIFF*/, "
			+ "handlers: /**SCHEMA_HANDLERS*/[]/**SCHEMA_HANDLERS*/, "
			+ "converters: /**SCHEMA_CONVERTERS*/{}/**SCHEMA_CONVERTERS*/, "
			+ "validators: /**SCHEMA_VALIDATORS*/{}/**SCHEMA_VALIDATORS*/ }; });");

	[Test]
	[Description("Rejects a data-bound combobox whose items use a list attribute of its own: the platform then never creates '<control attribute>_List' and the page stops at its loading mask.")]
	public void ValidateInsertedFieldSelfConsistency_WhenComboBoxHasItsOwnList_ReturnsError() {
		// Arrange
		string attributes = Control + "," + OwnList;

		// Act
		SchemaValidationResult result = Validate(attributes, ",\"items\":\"$UsrReasonItems\"");

		// Assert
		result.IsValid.Should().BeFalse(because: "a page with this body does not open");
		result.Errors.Should().ContainSingle(because: "the body has one such field")
			.Which.Should().Contain("Reason").And.Contain("$UsrReasonItems").And.Contain("UsrReason_List",
				because: "the error names the field, the wrong list and the list to use instead");
	}

	[TestCase(Control, "", TestName = "no items")]
	[TestCase(Control + "," + PlatformList, "", TestName = "platform list with a filter, no items")]
	[TestCase(Control + "," + PlatformList, ",\"items\":\"$UsrReason_List\"", TestName = "items bound to the platform list")]
	[TestCase(Control + "," + OwnList + "," + PlatformList, ",\"items\":\"$UsrReasonItems\"", TestName = "own list next to the platform list")]
	[TestCase(Control, ",\"items\":\"$InheritedItems\"", TestName = "items the body does not declare")]
	[TestCase(Control, ",\"items\":[]", TestName = "inline items")]
	[TestCase("\"UsrReason\":{}," + StaticList, ",\"items\":\"$UsrReasonItems\"", TestName = "static list, control without a value")]
	[TestCase("\"UsrReason\":{\"value\":null}," + StaticList, ",\"items\":\"$UsrReasonItems\"", TestName = "static list, control with an empty value")]
	[TestCase("\"UsrReason\":{\"value\":{\"value\":\"a\"},\"modelConfig\":{\"path\":\"PageParameters.Reason\"}}", "", TestName = "value next to a data source")]
	[Description("Accepts every combobox list shape that does not stop the page from opening.")]
	public void ValidateInsertedFieldSelfConsistency_WhenComboBoxListIsSafe_AddsNoListError(string attributes, string items) {
		// Arrange & Act
		SchemaValidationResult result = Validate(attributes, items);

		// Assert
		result.Errors.Should().NotContain(error => error.Contains("does not open"),
			because: "the platform creates or finds the list attribute for this shape");
	}

	[TestCase("", TestName = "preselected value, no items")]
	[TestCase(",\"items\":\"$UsrReasonItems\"", TestName = "preselected value, static list")]
	[Description("Rejects a combobox on an attribute with a value and no data source: the platform looks for that data source without a check, whatever the list is.")]
	public void ValidateInsertedFieldSelfConsistency_WhenComboBoxValueHasNoDataSource_ReturnsError(string items) {
		// Arrange
		string attributes = "\"UsrReason\":{\"value\":{\"value\":\"a\",\"displayValue\":\"A\"}}," + StaticList + "," + PlatformList;

		// Act
		SchemaValidationResult result = Validate(attributes, items);

		// Assert
		result.Errors.Should().ContainSingle(error => error.Contains("does not open"), because: "the page stops at its loading mask")
			.Which.Should().Contain("$UsrReason").And.Contain("crt.HandleViewModelInitRequest",
				because: "the error says where the value can be set instead");
	}

	[TestCase(",{\"operation\":\"insert\",\"name\":\"Second\",\"values\":" + PlainComboBox + "}", TestName = "inserted next to it")]
	[TestCase(",{\"operation\":\"insert\",\"name\":\"Box\",\"values\":{\"type\":\"crt.FlexContainer\",\"items\":[" + PlainComboBox + "]}}",
		TestName = "nested in a container")]
	[Description("Accepts a list of its own when another combobox on the same control has none: the platform then creates its list, and both work.")]
	public void ValidateInsertedFieldSelfConsistency_WhenAnotherComboBoxHasThePlatformList_AddsNoListError(string otherEntries) {
		// Arrange & Act
		SchemaValidationResult result = Validate(Control + "," + OwnList, ",\"items\":\"$UsrReasonItems\"", otherEntries: otherEntries);

		// Assert
		result.Errors.Should().NotContain(error => error.Contains("does not open"), because: "this page opens");
	}

	[Test]
	[Description("Accepts a list of its own on a combobox bound through 'value': the platform prepares the list only for 'control', and shipped pages use this shape.")]
	public void ValidateInsertedFieldSelfConsistency_WhenComboBoxIsBoundThroughValue_AddsNoListError() {
		// Arrange & Act
		SchemaValidationResult result = Validate(Control + "," + OwnList, ",\"items\":\"$UsrReasonItems\"", binding: "value");

		// Assert
		result.Errors.Should().NotContain(error => error.Contains("does not open"), because: "this page opens");
	}

	[Test]
	[Description("Leaves other field types alone: only the combobox gets a platform list.")]
	public void ValidateInsertedFieldSelfConsistency_WhenFieldIsNotComboBox_AddsNoListError() {
		// Arrange & Act
		SchemaValidationResult result = Validate(Control + "," + OwnList, ",\"items\":\"$UsrReasonItems\"", "crt.Input");

		// Assert
		result.Errors.Should().NotContain(error => error.Contains("does not open"),
			because: "the platform prepares a list for a combobox only");
	}
}
