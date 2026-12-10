using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Command;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Property("Module", "Command")]
public sealed class PrintableColumnReferenceReaderTests : BaseClioModuleTests {
	private static readonly Guid MsWordTypeId = Guid.Parse(ListPrintablesCommand.MsWordPrintableTypeId);

	// A reverse path as the designer stores it on a stand: [Activity:Contact].Type, with made-up UIds.
	private static readonly Guid ActivitySchemaUId = Guid.Parse("a5657e6b-3e1c-4a24-9f5b-3c7a8e2b1d01");
	private static readonly Guid ActivityContactColumnUId = Guid.Parse("a95a4e48-7d2f-4b1c-8e6a-5f3b2c1d0e02");
	private static readonly Guid ActivityTypeColumnUId = Guid.Parse("329a1823-1c4b-4d6e-9a2f-7b8c9d0e1f03");
	private static readonly Guid AccountColumnUId = Guid.Parse("b1b3e4f5-0a9b-4c8d-8e7f-6a5b4c3d2e04");
	private static readonly Guid AccountNameColumnUId = Guid.Parse("c2c4f5a6-1b0c-4d9e-9f8a-7b6c5d4e3f05");
	private static readonly Guid LeftColumnUId = Guid.Parse("d3d5a6b7-2c1d-4e0f-8a9b-8c7d6e5f4a06");
	private static readonly Guid ObjectUId = Guid.Parse("e4e6b7c8-3d2e-4f1a-9b0c-9d8e7f6a5b07");
	private static readonly Guid ReferenceColumnUId = Guid.Parse("f5f7c8d9-4e3f-4a2b-8c1d-0e9f8a7b6c08");
	private static readonly Guid LookupValue = Guid.Parse("fbe0acdc-cfc0-df11-b00f-001d60e938c6");
	private static readonly Guid SecondLookupValue = Guid.Parse("e2831dec-cfc0-df11-b00f-001d60e938c6");

	private IPrintableColumnReferenceReader _reader;

	[SetUp]
	public override void Setup() {
		base.Setup();
		_reader = Container.GetRequiredService<IPrintableColumnReferenceReader>();
	}

	private static PrintableRow Printable(string macrosSettings, string macrosList = null) =>
		new(Guid.NewGuid(), "Contact card", MsWordTypeId, "Contact", null, null, null, macrosSettings, macrosList);

	private static PrintableTablePartRow TablePart(string referenceColumn = null, string objectColumnPath = null,
		string macrosSettings = null, string macrosList = null, bool hasFilter = false, string filterSettings = null) =>
		new(Guid.NewGuid(), Guid.NewGuid(), "Activities", ObjectUId, referenceColumn, objectColumnPath, macrosSettings,
			macrosList, hasFilter, filterSettings);

	private static string Field(string caption, string metaPath, string subFilters = "null") =>
		$"{{\"caption\":\"{caption}\",\"metaPath\":\"{metaPath}\",\"subFilters\":{subFilters}}}";

	private static string FieldList(params string[] fields) => $"[{string.Join(",", fields)}]";

	private static string CompareFilterGroup(string columnPath, Guid value, string referenceSchemaName) =>
		"{\"className\":\"Terrasoft.FilterGroup\",\"items\":{\"f1\":{\"className\":\"Terrasoft.CompareFilter\","
		+ "\"filterType\":1,\"comparisonType\":3,\"isEnabled\":true,"
		+ $"\"leftExpression\":{{\"className\":\"Terrasoft.ColumnExpression\",\"expressionType\":0,\"columnPath\":\"{columnPath}\"}},"
		+ $"\"referenceSchemaName\":\"{referenceSchemaName}\","
		+ "\"rightExpression\":{\"className\":\"Terrasoft.ParameterExpression\",\"expressionType\":2,"
		+ $"\"parameter\":{{\"className\":\"Terrasoft.Parameter\",\"dataValueType\":10,\"value\":\"{value}\"}}}}}}}},"
		+ "\"logicalOperation\":0,\"isEnabled\":true,\"filterType\":6}";

	private static string Escape(string json) => json.Replace("\"", "\\\"");

	[TestCase("b1b3e4f5-0a9b-4c8d-8e7f-6a5b4c3d2e04", 1)]
	[TestCase("b1b3e4f5-0a9b-4c8d-8e7f-6a5b4c3d2e04.c2c4f5a6-1b0c-4d9e-9f8a-7b6c5d4e3f05", 2)]
	[TestCase(" b1b3e4f5-0a9b-4c8d-8e7f-6a5b4c3d2e04 ", 1)]
	[Description("A plain or dotted metaPath parses into one forward column segment per UId.")]
	public void ParseMetaPath_Should_Parse_Plain_And_Dotted_Paths(string metaPath, int expectedCount) {
		// Arrange
		string error;

		// Act
		IReadOnlyList<MetaPathSegment> segments = PrintableColumnReferenceReader.ParseMetaPath(metaPath, out error);

		// Assert
		error.Should().BeNull(because: "the path is well formed");
		segments.Should().HaveCount(expectedCount, because: "each dot-separated UId is one segment");
		segments.Should().AllBeOfType<ColumnSegment>(because: "a plain UId is a forward column segment");
		((ColumnSegment)segments[0]).ColumnUId.Should().Be(AccountColumnUId, because: "the first segment is the first UId");
	}

	[TestCase("=")]
	[TestCase(">")]
	[TestCase("<")]
	[TestCase("*")]
	[TestCase(">=")]
	[TestCase("**")]
	[Description("A prefix of one or two characters out of = > < * is accepted on a single-segment path.")]
	public void ParseMetaPath_Should_Accept_A_Prefix_On_A_Single_Segment(string prefix) {
		// Arrange
		string metaPath = $"{prefix}{AccountColumnUId}";

		// Act
		IReadOnlyList<MetaPathSegment> segments = PrintableColumnReferenceReader.ParseMetaPath(metaPath, out string error);

		// Assert
		error.Should().BeNull(because: "a prefix is valid on a single-segment path");
		segments.Should().ContainSingle(because: "the prefix is not a segment")
			.Which.Should().Be(new ColumnSegment(AccountColumnUId), because: "the prefix is stripped from the UId");
	}

	[TestCase("=")]
	[TestCase("*>")]
	[Description("A prefix on a multi-segment path is malformed, and the error names the cause.")]
	public void ParseMetaPath_Should_Refuse_A_Prefix_On_A_Multi_Segment_Path(string prefix) {
		// Arrange
		string metaPath = $"{prefix}{AccountColumnUId}.{AccountNameColumnUId}";

		// Act
		IReadOnlyList<MetaPathSegment> segments = PrintableColumnReferenceReader.ParseMetaPath(metaPath, out string error);

		// Assert
		segments.Should().BeNull(because: "a prefix is valid only on a single-segment path");
		error.Should().Contain("prefix", because: "the error names the prefix as the cause");
	}

	[Test]
	[Description("A reverse segment [schema:column] before the last segment parses with no left column, and the next segment is a forward column.")]
	public void ParseMetaPath_Should_Parse_A_Reverse_Segment() {
		// Arrange
		string metaPath = $"[{ActivitySchemaUId}:{ActivityContactColumnUId}].{ActivityTypeColumnUId}";

		// Act
		IReadOnlyList<MetaPathSegment> segments = PrintableColumnReferenceReader.ParseMetaPath(metaPath, out string error);

		// Assert
		error.Should().BeNull(because: "a reverse segment before the last segment is valid");
		segments.Should().Equal([new ReverseSegment(ActivitySchemaUId, ActivityContactColumnUId, null),
			new ColumnSegment(ActivityTypeColumnUId)], because: "the reverse segment names the schema and its column");
	}

	[Test]
	[Description("A reverse segment with a third UId carries it as the left column, the column of the current schema it points at.")]
	public void ParseMetaPath_Should_Parse_The_Left_Column_Of_A_Reverse_Segment() {
		// Arrange
		string metaPath = $"{AccountColumnUId}.[{ActivitySchemaUId}:{ActivityContactColumnUId}:{LeftColumnUId}].{ActivityTypeColumnUId}";

		// Act
		IReadOnlyList<MetaPathSegment> segments = PrintableColumnReferenceReader.ParseMetaPath(metaPath, out string error);

		// Assert
		error.Should().BeNull(because: "a three-part reverse segment is valid");
		segments.Should().HaveCount(3, because: "the path has a forward, a reverse and a forward segment");
		segments[1].Should().Be(new ReverseSegment(ActivitySchemaUId, ActivityContactColumnUId, LeftColumnUId),
			because: "the third UId is the left column");
	}

	[TestCase("{0}.[{1}:{2}]", "ends with a reverse segment")]
	[TestCase("[{1}:{2}]", "ends with a reverse segment")]
	[TestCase("[{1}].{0}", "malformed reverse segment")]
	[TestCase("[{1}:not-a-guid].{0}", "malformed reverse segment")]
	[TestCase("[{1}:{2}:{0}:{0}].{0}", "malformed reverse segment")]
	[TestCase("{0}..{0}", "empty segment")]
	[TestCase("Account.Name", "not a column UId")]
	[TestCase("", "empty segment")]
	[Description("A reverse segment last, a malformed reverse segment, an empty segment or a name instead of a UId is malformed, and the error names the cause.")]
	public void ParseMetaPath_Should_Name_A_Malformed_Path(string pattern, string expectedError) {
		// Arrange
		string metaPath = string.Format(pattern, AccountColumnUId, ActivitySchemaUId, ActivityContactColumnUId);

		// Act
		IReadOnlyList<MetaPathSegment> segments = PrintableColumnReferenceReader.ParseMetaPath(metaPath, out string error);

		// Assert
		segments.Should().BeNull(because: "the path is malformed");
		error.Should().Contain(expectedError, because: "the error names the cause");
	}

	[Test]
	[Description("The report's field list resolves against the report entity, and a malformed metaPath is a warning that names the field and the path.")]
	public void Read_Should_Resolve_Report_Macros_Against_The_Report_Entity() {
		// Arrange
		string reversePath = $"[{ActivitySchemaUId}:{ActivityContactColumnUId}].{ActivityTypeColumnUId}";
		string badPath = $"{AccountColumnUId}.[{ActivitySchemaUId}:{ActivityContactColumnUId}]";
		PrintableRow printable = Printable(FieldList(
			Field("Account", AccountColumnUId.ToString()),
			Field("Activity type", reversePath),
			Field("Broken", badPath)));

		// Act
		PrintableColumnReferenceSet result = _reader.Read(printable, []);

		// Assert
		result.Columns.Should().HaveCount(2, because: "the two well-formed fields are recorded");
		result.Columns.Should().OnlyContain(column => column.Base == PrintableReferenceBase.ReportEntity
			&& column.TablePartObjectUId == null, because: "the report's macros resolve against the report entity");
		result.Columns[0].Owner.Should().Contain("field 'Account'", because: "the reference names its field");
		result.Columns[1].Segments[0].Should().BeOfType<ReverseSegment>(because: "the stand's reverse path keeps its reverse segment");
		result.Warnings.Should().ContainSingle(because: "only the broken field is malformed")
			.Which.Should().Contain("field 'Broken'", because: "the warning names the field")
			.And.Contain(badPath, because: "the warning names the path")
			.And.Contain("ends with a reverse segment", because: "the warning names the cause");
	}

	[Test]
	[Description("A field's subFilters, stored as a JSON string holding a Terrasoft.FilterGroup, give a filter condition rooted at the path up to the last reverse segment, with its lookup GUID values and referenceSchemaName.")]
	public void Read_Should_Collect_SubFilters_Rooted_At_The_Last_Reverse_Segment() {
		// Arrange
		string reversePath = $"[{ActivitySchemaUId}:{ActivityContactColumnUId}].{ActivityTypeColumnUId}";
		string subFilters = $"\"{Escape(CompareFilterGroup("Type", LookupValue, "ActivityType"))}\"";
		PrintableRow printable = Printable(FieldList(Field("Activity type", reversePath, subFilters)));

		// Act
		PrintableColumnReferenceSet result = _reader.Read(printable, []);

		// Assert
		result.Warnings.Should().BeEmpty(because: "the field and its filter are well formed");
		PrintableFilterReference filter = result.Filters.Should().ContainSingle(because: "the filter group holds one condition").Subject;
		filter.Owner.Should().Contain("(subFilters)", because: "the condition names where it is stored");
		filter.Base.Should().Be(PrintableReferenceBase.ReportEntity, because: "the field is on the report");
		filter.RootPath.Should().Equal([new ReverseSegment(ActivitySchemaUId, ActivityContactColumnUId, null)],
			because: "subFilters filter the rows of the field's last reverse segment");
		filter.ColumnPath.Should().Be("Type", because: "the condition's column path is recorded");
		filter.ReferenceSchemaName.Should().Be("ActivityType", because: "the condition names its lookup schema");
		filter.LookupValues.Should().Equal([LookupValue], because: "the compared lookup value is collected");
	}

	[Test]
	[Description("subFilters on a field without a reverse segment are rooted at the base, and the values of an in-filter's right expressions are all collected.")]
	public void Read_Should_Root_SubFilters_At_The_Base_Without_A_Reverse_Segment() {
		// Arrange
		string inFilter = "{\"className\":\"Terrasoft.FilterGroup\",\"items\":{\"in\":{\"className\":\"Terrasoft.InFilter\","
			+ "\"leftExpression\":{\"columnPath\":\"Account.Type\"},"
			+ $"\"rightExpressions\":[{{\"parameter\":{{\"value\":\"{LookupValue}\"}}}},{{\"parameter\":{{\"value\":\"{SecondLookupValue}\"}}}}]}}}}}}";
		PrintableRow printable = Printable(FieldList(Field("Account", AccountColumnUId.ToString(), inFilter)));

		// Act
		PrintableColumnReferenceSet result = _reader.Read(printable, []);

		// Assert
		PrintableFilterReference filter = result.Filters.Should().ContainSingle(because: "the object-valued subFilters are read too").Subject;
		filter.RootPath.Should().BeEmpty(because: "a path without a reverse segment filters the base");
		filter.ColumnPath.Should().Be("Account.Type", because: "a dotted column path is kept as is");
		filter.ReferenceSchemaName.Should().BeNull(because: "the condition names no lookup schema");
		filter.LookupValues.Should().BeEquivalentTo([LookupValue, SecondLookupValue], because: "every right expression value is collected");
	}

	[Test]
	[Description("A filter condition that joins in reverse is a named warning, not a checked condition.")]
	public void Read_Should_Warn_About_A_Reverse_Join_In_A_Filter() {
		// Arrange
		string filterSettings = CompareFilterGroup("[Activity:Contact].Type", LookupValue, "ActivityType");
		PrintableTablePartRow tablePart = TablePart(filterSettings: filterSettings);

		// Act
		PrintableColumnReferenceSet result = _reader.Read(Printable(null), [tablePart]);

		// Assert
		result.Filters.Should().BeEmpty(because: "a reverse join resolves against another schema and is not checked");
		result.Warnings.Should().ContainSingle(warning => warning.Contains("[Activity:Contact].Type"),
			because: "the warning names the reverse join");
	}

	[Test]
	[Description("MacrosList is read when MacrosSettings is empty, and the warning for a malformed field names the list it came from.")]
	public void Read_Should_Read_MacrosList_When_MacrosSettings_Is_Empty() {
		// Arrange
		PrintableRow printable = Printable("  ", FieldList(Field("Account", AccountColumnUId.ToString()), "{\"caption\":\"No path\"}"));

		// Act
		PrintableColumnReferenceSet result = _reader.Read(printable, []);

		// Assert
		result.Columns.Should().ContainSingle(because: "the older field list is read")
			.Which.Segments.Should().Equal([new ColumnSegment(AccountColumnUId)], because: "the field's UId is parsed");
		result.Warnings.Should().ContainSingle(because: "the field without a metaPath is skipped")
			.Which.Should().Contain("field 'No path' has no metaPath", because: "the warning names the field");
	}

	[Test]
	[Description("MacrosSettings wins over MacrosList when both are set.")]
	public void Read_Should_Prefer_MacrosSettings_Over_MacrosList() {
		// Arrange
		PrintableRow printable = Printable(FieldList(Field("Account", AccountColumnUId.ToString())),
			FieldList(Field("Name", AccountNameColumnUId.ToString())));

		// Act
		PrintableColumnReferenceSet result = _reader.Read(printable, []);

		// Assert
		result.Columns.Should().ContainSingle(because: "only one field list is read")
			.Which.Segments.Should().Equal([new ColumnSegment(AccountColumnUId)], because: "MacrosSettings is the current field list");
	}

	[Test]
	[Description("The platform's lenient field list with unquoted property names is parsed.")]
	public void Read_Should_Parse_The_Lenient_Field_List() {
		// Arrange
		string lenient = $"[{{caption:\"Account\",metaPath:\"{AccountColumnUId}\",metaPathCaption:\"Account\","
			+ "aggregationType:\"None\",subFilters:null,dataValueType:\"Lookup\"}]";
		PrintableRow printable = Printable(lenient);

		// Act
		PrintableColumnReferenceSet result = _reader.Read(printable, []);

		// Assert
		result.Warnings.Should().BeEmpty(because: "the lenient format is the platform's own");
		result.Columns.Should().ContainSingle(because: "the one field is read")
			.Which.Owner.Should().Contain("field 'Account'", because: "the caption names the field");
	}

	[Test]
	[Description("ParseLenient reads unquoted property names and returns null for text that is not JSON.")]
	public void ParseLenient_Should_Read_Unquoted_Names_And_Refuse_Non_Json() {
		// Arrange
		const string lenient = "{caption:\"Account\",subFilters:null}";

		// Act
		Newtonsoft.Json.Linq.JToken parsed = PrintableColumnReferenceReader.ParseLenient(lenient);
		Newtonsoft.Json.Linq.JToken broken = PrintableColumnReferenceReader.ParseLenient("[{caption:");

		// Assert
		parsed?["caption"]?.ToString().Should().Be("Account", because: "an unquoted name is a property");
		broken.Should().BeNull(because: "text that is not JSON is not a field list");
	}

	[Test]
	[Description("A table part's ObjectId is a schema reference, its ReferenceColumn, macros and FilterSettings resolve against ObjectId, and its ObjectColumnPath against the report entity.")]
	public void Read_Should_Resolve_Each_Table_Part_Field_Against_Its_Own_Base() {
		// Arrange
		PrintableTablePartRow tablePart = TablePart(
			referenceColumn: ReferenceColumnUId.ToString(),
			objectColumnPath: AccountColumnUId.ToString(),
			macrosSettings: FieldList(Field("Type", ActivityTypeColumnUId.ToString())),
			filterSettings: CompareFilterGroup("Type", LookupValue, "ActivityType"));

		// Act
		PrintableColumnReferenceSet result = _reader.Read(Printable(null), [tablePart]);

		// Assert
		result.Warnings.Should().BeEmpty(because: "every field is well formed");
		result.Schemas.Should().ContainSingle(because: "the table part names its schema by UId")
			.Which.Should().Be(new PrintableSchemaReference("printable 'Contact card', table part 'Activities' (ObjectId)", ObjectUId),
				because: "ObjectId is the table part's schema");
		PrintableColumnReference reference = result.Columns.Single(column => column.Owner.EndsWith("(ReferenceColumn)"));
		reference.Base.Should().Be(PrintableReferenceBase.TablePartObject, because: "ReferenceColumn is a column of ObjectId");
		reference.TablePartObjectUId.Should().Be(ObjectUId, because: "the base is the table part's ObjectId");
		PrintableColumnReference objectColumnPath = result.Columns.Single(column => column.Owner.EndsWith("(ObjectColumnPath)"));
		objectColumnPath.Base.Should().Be(PrintableReferenceBase.ReportEntity, because: "ObjectColumnPath is a path of the report entity");
		PrintableColumnReference macro = result.Columns.Single(column => column.Owner.Contains("field 'Type'"));
		macro.Base.Should().Be(PrintableReferenceBase.TablePartObject, because: "the table part's macros resolve against ObjectId");
		macro.TablePartObjectUId.Should().Be(ObjectUId, because: "the base is the table part's ObjectId");
		PrintableFilterReference filter = result.Filters.Should().ContainSingle(because: "FilterSettings holds one condition").Subject;
		filter.Owner.Should().EndWith("(FilterSettings)", because: "the condition names where it is stored");
		filter.Base.Should().Be(PrintableReferenceBase.TablePartObject, because: "FilterSettings filters the rows of ObjectId");
		filter.TablePartObjectUId.Should().Be(ObjectUId, because: "the base is the table part's ObjectId");
		filter.RootPath.Should().BeEmpty(because: "FilterSettings is rooted at ObjectId itself");
	}

	[Test]
	[Description("A ReferenceColumn in caption form is a warning that names the table part and the caption, not a checked column.")]
	public void Read_Should_Warn_About_A_Caption_Form_Reference_Column() {
		// Arrange
		PrintableTablePartRow tablePart = TablePart(referenceColumn: "Contact");

		// Act
		PrintableColumnReferenceSet result = _reader.Read(Printable(null), [tablePart]);

		// Assert
		result.Columns.Should().BeEmpty(because: "a caption cannot be resolved to a column UId");
		result.Warnings.Should().ContainSingle(because: "the caption-form reference is reported once")
			.Which.Should().Contain("table part 'Activities'", because: "the warning names the table part")
			.And.Contain("by caption ('Contact')", because: "the warning names the caption");
	}

	[Test]
	[Description("A binary Filter with empty FilterSettings is a warning that names the table part; a table part with neither has none.")]
	public void Read_Should_Warn_About_A_Binary_Filter_Without_FilterSettings() {
		// Arrange
		PrintableTablePartRow withBinaryFilter = TablePart(hasFilter: true, filterSettings: " ");
		PrintableTablePartRow withoutFilter = TablePart(hasFilter: false) with { Name = "Plain" };

		// Act
		PrintableColumnReferenceSet result = _reader.Read(Printable(null), [withBinaryFilter, withoutFilter]);

		// Assert
		result.Warnings.Should().ContainSingle(because: "only the binary-only filter is unchecked")
			.Which.Should().Contain("table part 'Activities'", because: "the warning names the table part")
			.And.Contain("binary Filter", because: "the warning names the binary filter as the cause");
		result.Filters.Should().BeEmpty(because: "the binary filter is not read");
	}

	[TestCase("{\"caption\":\"x\"}", "is not a field list")]
	[TestCase("not json at all", "is not a field list")]
	[TestCase("[\"text\"]", "holds an entry that is not a field")]
	[TestCase("[{\"caption\":\"Numeric path\",\"metaPath\":5}]", "field 'Numeric path' has no metaPath")]
	[Description("A field list that is not an array, an entry that is not an object, and a field whose metaPath is not text are named warnings.")]
	public void Read_Should_Name_Other_Malformed_Entries(string macrosSettings, string expected) {
		// Arrange
		PrintableRow printable = Printable(macrosSettings);

		// Act
		PrintableColumnReferenceSet result = _reader.Read(printable, []);

		// Assert
		result.Columns.Should().BeEmpty(because: "nothing well formed is in the list");
		result.Warnings.Should().ContainSingle(because: "the malformed entry is reported once")
			.Which.Should().Contain(expected, because: "the warning names the entry and the cause")
			.And.Contain("printable 'Contact card'", because: "the warning names the printable");
	}

	[Test]
	[Description("A FilterSettings value that is not a filter group is a named warning.")]
	public void Read_Should_Name_A_FilterSettings_That_Is_Not_A_Filter_Group() {
		// Arrange
		PrintableTablePartRow tablePart = TablePart(filterSettings: "[1,2]");

		// Act
		PrintableColumnReferenceSet result = _reader.Read(Printable(null), [tablePart]);

		// Assert
		result.Warnings.Should().ContainSingle(because: "the filter cannot be read")
			.Which.Should().Contain("is not a filter group", because: "the warning names the cause")
			.And.Contain("(FilterSettings)", because: "the warning names the field");
	}
}
