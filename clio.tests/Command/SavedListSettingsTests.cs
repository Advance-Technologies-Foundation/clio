using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>
/// APD-21135: whose saved layout of a list a page write leaves broken ("Column not found") or on the columns it
/// replaced. The saved-settings shapes are the ones read from <c>SysProfileData</c> on a local Creatio on 20 Dec 2026;
/// the rules are the ones the same stand's Freedom UI bundle applies. The page is the D&amp;M rehearsal's request list
/// before and after its 0.00 fix, from the Accelerator project's page snapshots.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class SavedListSettingsTests {

	private const string SelectUrl = "http://sandbox/0/DataService/json/SyncReply/SelectQuery";

	private static readonly ObjectColumns TradeRequestColumns = new(new HashSet<string>(StringComparer.Ordinal) {
		"Id", "UsrName", "UsrBestBid", "UsrEquity", "UsrLeasingAgent", "CreatedOn"
	});

	// The D&M rehearsal (20 Dec 2026, PB-47): before the 0.00 fix the list showed the object's columns PDS_UsrBestBid
	// and PDS_UsrEquity; the fix replaced them on the list with page attributes UsrBestBidShown and UsrEquityShown.
	// The page still declares PDS_UsrBestBid and PDS_UsrEquity as row attributes.
	private static PageBundleInfo PageBefore() => Page(
		"""
		{"id":"1","code":"PDS_UsrName","path":"UsrName"},
		{"id":"2","code":"PDS_UsrBestBid","path":"UsrBestBid"},
		{"id":"3","code":"PDS_UsrEquity","path":"UsrEquity"},
		{"id":"4","code":"PDS_UsrLeasingAgent","path":"UsrLeasingAgent"}
		""",
		"""
		"PDS_UsrName":{"modelConfig":{"path":"PDS.UsrName"}},
		"PDS_UsrBestBid":{"modelConfig":{"path":"PDS.UsrBestBid"}},
		"PDS_UsrEquity":{"modelConfig":{"path":"PDS.UsrEquity"}},
		"PDS_UsrLeasingAgent":{"modelConfig":{"path":"PDS.UsrLeasingAgent"}}
		""");

	private static PageBundleInfo PageAfter() => Page(
		"""
		{"id":"1","code":"PDS_UsrName","caption":"Name"},
		{"id":"2","code":"UsrBestBidShown","caption":"Best bid"},
		{"id":"3","code":"UsrEquityShown","caption":"Equity"},
		{"id":"4","code":"PDS_UsrLeasingAgent","caption":"Leasing agent"}
		""",
		"""
		"PDS_UsrName":{"modelConfig":{"path":"PDS.UsrName"}},
		"PDS_UsrBestBid":{"modelConfig":{"path":"PDS.UsrBestBid"}},
		"PDS_UsrEquity":{"modelConfig":{"path":"PDS.UsrEquity"}},
		"UsrBestBidShown":{},"UsrEquityShown":{},
		"PDS_UsrLeasingAgent":{"modelConfig":{"path":"PDS.UsrLeasingAgent"}}
		""");

	private static PageBundleInfo Page(string columns, string itemAttributes) => new() {
		ViewConfig = JsonNode.Parse($$"""
			[{"type":"crt.GridContainer","columns":["minmax(32px, 1fr)"],"items":[
			  {"type":"crt.DataGrid","name":"DataTable","items":"$Items","columns":[{{columns}}]}],
			  "name":"MainContainer"}]
			""")!.AsArray(),
		ViewModelConfig = JsonNode.Parse("""
			{"attributes":{"Items":{"isCollection":true,"modelConfig":{"path":"PDS",
			  "sortingConfig":{"attributeName":"ItemsSorting"}},
			  "viewModelConfig":{"attributes":{
			""" + itemAttributes + """
			}}},"ItemsSorting":{}}}
			""")!.AsObject(),
		ModelConfig = JsonNode.Parse("""
			{"dataSources":{"PDS":{"type":"crt.EntityDataSource","config":{"entitySchemaName":"UsrTradeRequest"}}}}
			""")!.AsObject()
	};

	// The older shape (Cases_ListPage on the local stand): columns with code and path, sorting in the view model.
	// Saved before the 0.00 fix.
	private const string SupervisorBeforeTheFix = """
		{"name":"","schema":{"viewConfigDiff":[{"operation":"merge","name":"DataTable","values":{"columns":[
		  {"id":"1","code":"PDS_UsrName","path":"UsrName","width":200},
		  {"id":"2","code":"PDS_UsrBestBid","path":"UsrBestBid","width":120},
		  {"id":"4","code":"PDS_UsrLeasingAgent","path":"UsrLeasingAgent","width":150}]}}],
		 "viewModelConfig":{"attributes":{"ItemsSorting":{"value":[{"direction":"desc","columnName":"UsrBestBid"}]}}},
		 "modelConfig":{}}}
		""";

	// The newer shape (TechnicalUsers_ListPage on the local stand): _designOptions.designSettings, with the primary
	// column saved without a code, as the stand keeps it. Saved before the 0.00 fix.
	private const string AllEmployeesBeforeTheFix = """
		{"name":"A29A3BA5-4B0D-DE11-9A51-005056C00008","schema":{"viewConfigDiff":[{"operation":"merge","name":"DataTable",
		 "values":{"_designOptions":{"designSettings":{
		  "columns":[
		   {"modelMetadata":{"name":"Id","path":"Id"}},
		   {"viewMetadata":{"id":"1","code":"PDS_UsrName"},"modelMetadata":{"type":"default","path":"UsrName","name":"UsrName"}},
		   {"viewMetadata":{"id":"3","code":"PDS_UsrEquity"},"modelMetadata":{"type":"default","path":"UsrEquity","name":"UsrEquity"}}]}}}}],
		 "viewModelConfig":{},"modelConfig":{}}}
		""";

	private static string DesignSettings(params string[] columns) => """
		{"name":"","schema":{"viewConfigDiff":[{"operation":"merge","name":"DataTable",
		 "values":{"_designOptions":{"designSettings":{"columns":[
		   {"modelMetadata":{"name":"Id","path":"Id"}},
		   {"viewMetadata":{"id":"1","code":"PDS_UsrName"},"modelMetadata":{"type":"default","path":"UsrName","name":"UsrName"}},
		""" + string.Join(",", columns) + """
		]}}}}],"viewModelConfig":{},"modelConfig":{}}}
		""";

	private const string UserAddedCreatedOn =
		"""{"viewMetadata":{"id":"9","code":"PDS_CreatedOn"},"modelMetadata":{"type":"default","path":"CreatedOn","name":"CreatedOn"}}""";

	private static SavedListSettingsReport Analyze(params SavedPageSettingsRow[] rows) =>
		SavedListSettingsAnalyzer.Analyze(new SavedPageSettingsRead(rows, null), PageBefore(), null, PageAfter(),
			_ => TradeRequestColumns);

	// The older shape with the owner's own row attributes in its saved view model, as a saved lookup list keeps them
	// (Schema__BaseLookupPageTemplate__Tag on the local stand, 21 Dec 2026).
	private static string OlderShapeWithOwnAttributes(string columns, string attributes) =>
		"""{"name":"","schema":{"viewConfigDiff":[{"operation":"merge","name":"DataTable","values":{"columns":["""
		+ columns
		+ """]}}],"viewModelConfig":{"attributes":{"Items":{"viewModelConfig":{"attributes":{"""
		+ attributes
		+ """}}}}},"modelConfig":{}}}""";

	private static string OlderShapeSorting(params string[] columnNames) => """
		{"name":"","schema":{"viewConfigDiff":[],"viewModelConfig":{"attributes":{"ItemsSorting":{"value":[
		""" + string.Join(",", columnNames.Select(name => $$"""{"direction":"asc","columnName":"{{name}}"}""")) + """
		]}}},"modelConfig":{}}}
		""";

	[Test]
	[Description("The rehearsal's case: Supervisor's layout, saved before the 0.00 fix, keeps PDS_UsrBestBid, which the fix replaced on the list with UsrBestBidShown. The page still builds that column, so it is not broken: Supervisor keeps the old column and misses the new one.")]
	public void Analyze_ShouldPutTheRehearsalReplaceInReplaced() {
		// Act
		SavedListSettingsReport report = Analyze(new SavedPageSettingsRow("Supervisor", false, SupervisorBeforeTheFix));

		// Assert
		report.Should().NotBeNull(because: "Supervisor's layout keeps a column this save took off the list");
		report.Replaced.Should().ContainSingle(because: "one owner and one list are affected").Which.Should().BeEquivalentTo(
			new SavedListSettingsOwner("Supervisor", "user", "DataTable", ["PDS_UsrBestBid"]),
			because: "the column was on the list before this save and is not after it");
		report.Broken.Should().BeNull(
			because: "the page still declares PDS_UsrBestBid as a row attribute and UsrBestBid is still a column of the object");
		report.Note.Should().Be(string.Join(" ", SavedListSettingsAnalyzer.ReplacedNote,
			SavedListSettingsAnalyzer.FixNote, SavedListSettingsAnalyzer.NobodyChangedNote),
			because: "a report with only replaced owners explains replaced, the fix and that nothing was changed");
		report.Note.Should().StartWith(
			"The people in replaced set up this list their own way before this change (they sorted it, resized it or "
			+ "picked its columns), so they still see the old columns instead of the new ones. Each of them gets the "
			+ "current list by opening the list's settings and choosing \"Restore default settings\"; for a role, an "
			+ "administrator saves the role's default layout again.",
			because: "this is the text the agent passes on, as the AI Accelerator PR session approved it on 21 Dec 2026");
	}

	[Test]
	[Description("A role's defaults in the newer shape: the replaced column is named, and the primary column saved without a code ({name: Id, path: Id}) is in neither list.")]
	public void Analyze_ShouldNameTheRole_AndLeaveThePrimaryColumnOut() {
		// Act
		SavedListSettingsReport report = Analyze(new SavedPageSettingsRow("All employees", true, AllEmployeesBeforeTheFix));

		// Assert
		report.Replaced.Should().ContainSingle(because: "the role's defaults keep PDS_UsrEquity, which this save replaced")
			.Which.Should().BeEquivalentTo(
				new SavedListSettingsOwner("All employees", "role", "DataTable", ["PDS_UsrEquity"]),
				because: "a role is named as a role, with the replaced column's code");
		report.Broken.Should().BeNull(because: "Id is the primary column the stand saves without a code, not a list column");
	}

	[Test]
	[Description("A column a user added from the object is saved with its own path, so the browser builds it: it is in neither list, and a layout with nothing else to report gives no report.")]
	public void Analyze_ShouldNameNobody_ForAColumnAUserAdded() {
		// Act
		SavedListSettingsReport report = Analyze(
			new SavedPageSettingsRow("Supervisor", false, DesignSettings(UserAddedCreatedOn)));

		// Assert
		report.Should().BeNull(because: "the column was never on the list, and CreatedOn is still a column of the object");
	}

	[Test]
	[Description("An aggregated column a user added (\"Number of activities\") is saved on a backward reference, [Activity:UsrTradeRequest].Id, which the browser builds; it is in neither list, even though no object column is named [Activity:UsrTradeRequest].")]
	public void Analyze_ShouldNameNobody_ForAnAggregatedColumnAUserAdded() {
		// Arrange
		string layout = DesignSettings("""
			{"viewMetadata":{"id":"9","code":"NumberOfActivities"},
			 "modelMetadata":{"type":"aggregation","name":"NumberOfActivities","path":"[Activity:UsrTradeRequest].Id",
			  "aggregationConfig":{"aggregationFunction":"Count"}}}
			""");

		// Act
		SavedListSettingsReport report = Analyze(new SavedPageSettingsRow("Supervisor", false, layout));

		// Assert
		report.Should().BeNull(because: "the browser builds an aggregated column from its own path, so nobody sees \"Column not found\" and nobody should restore defaults and lose it");
	}

	[Test]
	[Description("A saved column whose own path is no longer a column of the object cannot be built, so it is in broken; a column saved without a path that the page no longer declares is broken too.")]
	public void Analyze_ShouldPutAColumnTheListCannotBuildInBroken() {
		// Arrange
		string layout = DesignSettings(
			"""{"viewMetadata":{"id":"7","code":"PDS_UsrOldPrice"},"modelMetadata":{"type":"default","path":"UsrOldPrice","name":"UsrOldPrice"}}""",
			"""{"viewMetadata":{"id":"8","code":"UsrBidText"}}""",
			UserAddedCreatedOn);

		// Act
		SavedListSettingsReport report = Analyze(new SavedPageSettingsRow("Supervisor", false, layout));

		// Assert
		report.Broken.Should().ContainSingle(because: "one owner and one list are affected").Which.Should().BeEquivalentTo(
			new SavedListSettingsOwner("Supervisor", "user", "DataTable", ["PDS_UsrOldPrice", "UsrBidText"]),
			options => options.WithStrictOrdering(),
			because: "UsrOldPrice is no longer an object column and UsrBidText has no row attribute, while CreatedOn is built from its path");
		report.Replaced.Should().BeNull(because: "neither column was on the list before this save");
		report.Note.Should().Be(string.Join(" ", SavedListSettingsAnalyzer.BrokenNote,
			SavedListSettingsAnalyzer.FixNote, SavedListSettingsAnalyzer.NobodyChangedNote),
			because: "a report with only broken owners explains broken, the fix and that nothing was changed");
		report.Note.Should().StartWith(
			"The people in broken set up this list their own way earlier (they sorted it, resized it or picked its "
			+ "columns), and their layout names a column the list can no longer show, so they see \"Column not found\" "
			+ "there.",
			because: "this is the text the agent passes on, as the AI Accelerator PR session approved it on 21 Dec 2026");
		report.Note.Should().EndWith("clio changed nobody's settings.",
			because: "the note always says clio only read the settings");
	}

	[Test]
	[Description("Review of 71c6919 (Alexandr-Kravchuk): an older-shape saved column's own path builds no row attribute in the browser, so a column the page no longer declares shows \"Column not found\" even when its path is still an object column. Before the fix the path exempted it, and the owner went unnamed.")]
	public void Analyze_ShouldPutAnOlderShapeColumnThePageNoLongerDeclaresInBroken() {
		// Arrange
		string layout = SupervisorBeforeTheFix.Replace(
			"""{"id":"4","code":"PDS_UsrLeasingAgent","path":"UsrLeasingAgent","width":150}""",
			"""{"id":"4","code":"PDS_UsrLeasingAgent","path":"UsrLeasingAgent","width":150},{"id":"9","code":"PDS_CreatedOn","path":"CreatedOn","width":90}""");

		// Act
		SavedListSettingsReport report = Analyze(new SavedPageSettingsRow("Supervisor", false, layout));

		// Assert
		report.Broken.Should().ContainSingle(because: "Supervisor's layout names a column the list cannot show")
			.Which.Should().BeEquivalentTo(
				new SavedListSettingsOwner("Supervisor", "user", "DataTable", ["PDS_CreatedOn"]),
				because: "the page declares no PDS_CreatedOn and the older shape's own path builds none, although CreatedOn is an object column");
		report.Replaced.Should().ContainSingle(because: "the same layout still keeps the replaced PDS_UsrBestBid")
			.Which.Columns.Should().Equal(["PDS_UsrBestBid"], because: "broken and replaced are told apart per column");
	}

	[Test]
	[Description("An older-shape layout that declares its own row attribute for a column (as a saved lookup list does) has that column built for its owner: it is judged by the object column the attribute shows, in either form the browser merges (viewModelConfig or a viewModelConfigDiff merge).")]
	public void Analyze_ShouldJudgeAnOlderShapeColumnByItsOwnRowAttribute() {
		// Arrange
		string viewModelConfigForm = OlderShapeWithOwnAttributes(
			"""
			{"id":"1","code":"PDS_UsrName","path":"UsrName"},
			{"id":"8","code":"PDS_CreatedOn","path":"CreatedOn"},
			{"id":"9","code":"PDS_UsrOldPrice","path":"UsrOldPrice"},
			{"id":"10","code":"OtherDS_Total","path":"Total"}
			""",
			"""
			"PDS_CreatedOn":{"modelConfig":{"path":"PDS.CreatedOn"}},
			"PDS_UsrOldPrice":{"modelConfig":{"path":"PDS.UsrOldPrice"}},
			"OtherDS_Total":{"modelConfig":{"path":"OtherDS.Total"}}
			""");
		string viewModelConfigDiffForm = """
			{"name":"","schema":{"viewConfigDiff":[{"operation":"merge","name":"DataTable","values":{"columns":[
			  {"id":"8","code":"PDS_CreatedOn","path":"CreatedOn"}]}}],
			 "viewModelConfigDiff":[{"operation":"merge","path":["attributes","Items","viewModelConfig","attributes"],
			  "values":{"PDS_CreatedOn":{"modelConfig":{"path":"PDS.CreatedOn"}}}}],
			 "modelConfigDiff":[]}}
			""";

		// Act
		SavedListSettingsReport report = Analyze(
			new SavedPageSettingsRow("Supervisor", false, viewModelConfigForm),
			new SavedPageSettingsRow("Manager", false, viewModelConfigDiffForm));

		// Assert
		report.Broken.Should().ContainSingle(because: "only Supervisor's own attribute shows a column the object lost")
			.Which.Should().BeEquivalentTo(
				new SavedListSettingsOwner("Supervisor", "user", "DataTable", ["PDS_UsrOldPrice"]),
				because: "PDS.CreatedOn is still an object column, and OtherDS.Total reads another data source, which clio does not judge");
		report.Replaced.Should().BeNull(because: "none of these columns was on the list before this save");
	}

	[Test]
	[Description("Review of 71c6919: an older-shape saved sort is broken only when it names neither a list column nor a column of the object; with the object's columns unknown it is not judged.")]
	public void Analyze_ShouldJudgeAnOlderShapeSortByTheListAndTheObject() {
		// Arrange
		SavedPageSettingsRead read = new(
			[new SavedPageSettingsRow("Supervisor", false, OlderShapeSorting("UsrName", "CreatedOn", "UsrGone"))], null);

		// Act
		SavedListSettingsReport known = SavedListSettingsAnalyzer.Analyze(read, PageBefore(), null, PageAfter(),
			_ => TradeRequestColumns);
		SavedListSettingsReport unknown = SavedListSettingsAnalyzer.Analyze(read, PageBefore(), null, PageAfter(),
			_ => null);

		// Assert
		known.Broken.Should().ContainSingle(because: "one owner sorts the list by a column that is gone")
			.Which.Columns.Should().Equal(["UsrGone"],
				because: "UsrName is a list column's path and CreatedOn an object column, while UsrGone is neither");
		unknown.Should().BeNull(because: "with the object's columns unknown, a sort is never reported on a guess");
	}

	[Test]
	[Description("An owner with two rows for the page (one per culture on the stand) is named once per list, with both rows' columns.")]
	public void Analyze_ShouldNameAnOwnerOnce_WhenItHasARowPerCulture() {
		// Act
		SavedListSettingsReport report = Analyze(
			new SavedPageSettingsRow("All employees", true, AllEmployeesBeforeTheFix),
			new SavedPageSettingsRow("All employees", true, SupervisorBeforeTheFix));

		// Assert
		report.Replaced.Should().ContainSingle(because: "one owner is named once per list")
			.Which.Columns.Should().Equal(["PDS_UsrEquity", "PDS_UsrBestBid"], because: "both rows' columns are merged");
	}

	[Test]
	[Description("Saved layouts that match the page, unreadable rows and a list that is gone from the page give no report.")]
	public void Analyze_ShouldReportNothing_WhenNoSavedLayoutIsBrokenOrReplaced() {
		// Arrange
		string current = DesignSettings("""{"viewMetadata":{"id":"2","code":"UsrBestBidShown"}}""");
		string goneList = SupervisorBeforeTheFix.Replace("\"name\":\"DataTable\"", "\"name\":\"OldBidsList\"")
			.Replace("\"ItemsSorting\"", "\"OldBidsSorting\"");

		// Act
		SavedListSettingsReport report = Analyze(
			new SavedPageSettingsRow("Supervisor", false, current),
			new SavedPageSettingsRow("Manager", false, goneList),
			new SavedPageSettingsRow("Broken", false, "not json"),
			new SavedPageSettingsRow("Shapeless", false, """{"schema":{"viewModelConfig":"x","viewConfigDiff":[{"name":"DataTable","values":{"_designOptions":5}}]}}"""),
			new SavedPageSettingsRow("Empty", false, null));

		// Assert
		report.Should().BeNull(because: "a report that names nobody would be noise on every page write");
	}

	[Test]
	[Description("With the object's columns unknown, a saved column with its own path is not judged, so a guess never reports a working column as broken.")]
	public void Analyze_ShouldNotJudgeAColumnWithItsOwnPath_WhenTheObjectsColumnsAreUnknown() {
		// Arrange
		string layout = DesignSettings(
			"""{"viewMetadata":{"id":"7","code":"PDS_UsrOldPrice"},"modelMetadata":{"type":"default","path":"UsrOldPrice","name":"UsrOldPrice"}}""",
			"""{"viewMetadata":{"id":"8","code":"UsrBidText"}}""");

		// Act
		SavedListSettingsReport report = SavedListSettingsAnalyzer.Analyze(
			new SavedPageSettingsRead([new SavedPageSettingsRow("Supervisor", false, layout)], null),
			PageBefore(), null, PageAfter(), _ => null);

		// Assert
		report.Broken.Should().ContainSingle(because: "one owner has a column the list cannot show")
			.Which.Columns.Should().Equal(["UsrBidText"],
				because: "a column without a row attribute is broken whatever the object has, and one with its own path is not judged");
	}

	[Test]
	[Description("Review of 71c6919: without the page as it was before the save, a report that names somebody says why the comparison was skipped, and a check that would name nobody gives no report.")]
	public void Analyze_ShouldSayWhy_WhenThePageBeforeTheSaveIsUnknown() {
		// Arrange
		string brokenLayout = DesignSettings("""{"viewMetadata":{"id":"8","code":"UsrBidText"}}""");

		// Act
		SavedListSettingsReport nobody = SavedListSettingsAnalyzer.Analyze(
			new SavedPageSettingsRead([new SavedPageSettingsRow("Supervisor", false, SupervisorBeforeTheFix)], null),
			null, "timeout", PageAfter(), _ => TradeRequestColumns);
		SavedListSettingsReport somebody = SavedListSettingsAnalyzer.Analyze(
			new SavedPageSettingsRead([new SavedPageSettingsRow("Supervisor", false, brokenLayout)], null),
			null, "timeout", PageAfter(), _ => TradeRequestColumns);

		// Assert
		nobody.Should().BeNull(
			because: "the answer has no saved-list-settings field when it would name nobody; the probe puts the reason in warnings");
		somebody.Broken.Should().ContainSingle(because: "a broken column is found without the page before the save")
			.Which.Columns.Should().Equal(["UsrBidText"], because: "UsrBidText has no row attribute");
		somebody.Replaced.Should().BeNull(because: "replaced needs the page before the save");
		somebody.Note.Should().Be(string.Join(" ", SavedListSettingsAnalyzer.BrokenNote, SavedListSettingsAnalyzer.FixNote,
			NotComparedTimeout, SavedListSettingsAnalyzer.NobodyChangedNote),
			because: "the note says the comparison was skipped, and why");
		NotComparedTimeout.Should().Contain("(timeout)", because: "the reason the page could not be read is named");
	}

	[Test]
	[Description("Review of f2512b159: a page with more saved rows than clio reads is never reported as checked in full: the note says so in a report, and a warning says so when the report would name nobody.")]
	public void Analyze_ShouldSayThePageWasReadInPart_WhenItHasMoreRowsThanTheLimit() {
		// Arrange
		SavedPageSettingsRead replaced = new([new SavedPageSettingsRow("Supervisor", false, SupervisorBeforeTheFix)],
			null, IsTruncated: true);
		SavedPageSettingsRead uncheckedOwner = new([new SavedPageSettingsRow("Supervisor", false, null)],
			"SelectQuery failed: NotSupportedException", IsTruncated: true);
		SavedPageSettingsRead nobody = new([new SavedPageSettingsRow("Supervisor", false, DesignSettings(UserAddedCreatedOn))],
			null, IsTruncated: true);

		// Act
		SavedListSettingsReport replacedReport = SavedListSettingsAnalyzer.Analyze(replaced, PageBefore(), null,
			PageAfter(), _ => TradeRequestColumns);
		SavedListSettingsReport uncheckedReport = SavedListSettingsAnalyzer.Analyze(uncheckedOwner, null, null, null, _ => null);
		SavedListSettingsOutcome nobodyOutcome = SavedListSettingsProbe.After(
			SavedListSettingsProbe.Before(() => nobody, PageBefore), PageAfter, _ => TradeRequestColumns);

		// Assert
		replacedReport.Note.Should().Contain(SavedListSettingsAnalyzer.TruncatedNote,
			because: "other affected people may be among the rows that were not read");
		uncheckedReport.Note.Should().EndWith(SavedListSettingsAnalyzer.TruncatedNote,
			because: "the unchecked owners are not all the owners either");
		nobodyOutcome.Report.Should().BeNull(because: "nobody in the rows read is affected");
		nobodyOutcome.Warning.Should().Be(
			SavedListSettingsProbe.PartialWarningPrefix + SavedListSettingsAnalyzer.TruncatedNote,
			because: "silence would read as nobody being affected");
	}

	[Test]
	[Description("Review of f2512b159: a saved row that names neither a user nor a contact is reported under its row Id, as an owner of unknown kind, never as a user without a name.")]
	public void Analyze_ShouldLabelARowThatNamesNobody() {
		// Arrange
		SavedPageSettingsRow nameless = new("SysProfileData row 6f0f7e52-1c1a-4d3e-9b55-0c1105e00001", false,
			SupervisorBeforeTheFix, NamesOwner: false);

		// Act
		SavedListSettingsReport report = Analyze(nameless);

		// Assert
		report.Replaced.Should().ContainSingle(because: "its layout keeps the replaced column")
			.Which.Should().BeEquivalentTo(new { Owner = nameless.Owner, OwnerKind = "unknown" },
				because: "the row Id is what an administrator can look up");
	}

	[Test]
	[Description("Where the site does not let clio read the saved settings, the owners are named as unchecked, with the site's reason.")]
	public void Analyze_ShouldNameUncheckedOwners_WhenTheSavedSettingsCannotBeRead() {
		// Act
		SavedListSettingsReport report = SavedListSettingsAnalyzer.Analyze(
			new SavedPageSettingsRead([
				new SavedPageSettingsRow("Supervisor", false, null),
				new SavedPageSettingsRow("All employees", true, null),
				new SavedPageSettingsRow("Supervisor", false, null)
			], "SelectQuery failed: NotSupportedException"),
			null, null, null, _ => throw new AssertionException("nothing can be compared"));

		// Assert
		report.UncheckedOwners.Should().Equal(["Supervisor", "All employees (role)"],
			because: "each owner is named once, a role as a role");
		report.Broken.Should().BeNull(because: "nothing could be compared");
		report.Replaced.Should().BeNull(because: "nothing could be compared");
		report.Note.Should().Be(string.Format(SavedListSettingsAnalyzer.UncheckedNoteFormat,
			"SelectQuery failed: NotSupportedException"), because: "the note passes the site's reason on");
	}

	[Test]
	[Description("The reader asks SysProfileData for the page's Schema__ key with ObjectData, and tells roles from users by the owner's unit type.")]
	public void Read_ShouldSelectThePagesKey_AndTellRolesFromUsers() {
		// Arrange
		(IApplicationClient client, IServiceUrlBuilder urls) = Arrange();
		client.ExecutePostRequest(SelectUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""
				{"success":true,"rows":[
				 {"SysUserName":"Supervisor","SysUserType":4,"ContactName":"","ObjectData":"{}"},
				 {"SysUserName":"All employees","SysUserType":6,"ContactName":"","ObjectData":"{}"},
				 {"SysUserName":"","SysUserType":null,"ContactName":"Old user","ObjectData":null},
				 {"Id":"6f0f7e52-1c1a-4d3e-9b55-0c1105e00001","SysUserName":"","ContactName":"","ObjectData":"{}"}]}
				""");

		// Act
		SavedPageSettingsRead read = new SavedPageSettingsReader(client, urls).Read("UsrTradeRequest_ListPage");

		// Assert
		read.ObjectDataFailure.Should().BeNull(because: "the site answered the select with ObjectData");
		read.Rows.Should().Equal([
			new SavedPageSettingsRow("Supervisor", false, "{}"),
			new SavedPageSettingsRow("All employees", true, "{}"),
			new SavedPageSettingsRow("Old user", false, null),
			new SavedPageSettingsRow("SysProfileData row 6f0f7e52-1c1a-4d3e-9b55-0c1105e00001", false, "{}", NamesOwner: false)
		], because: "a user type 4 is a user, any other unit type a role, a row without a user is named by its contact, and "
			+ "a row without either by its Id");
		read.IsTruncated.Should().BeFalse(because: "every row was read");
		string body = (string)client.ReceivedCalls().Single().GetArguments()[1];
		body.Should().Contain("\"SysProfileData\"", because: "the saved settings live in SysProfileData")
			.And.Contain("Schema__UsrTradeRequest_ListPage", because: "Freedom UI keys them by Schema__ and the page name")
			.And.Contain("\"ObjectData\"", because: "the saved diff is what gets compared");
	}

	[Test]
	[Description("A site that refuses ObjectData in a select still gets its owners named: the reader asks again without it and passes the refusal on.")]
	public void Read_ShouldAskAgainWithoutObjectData_WhenTheSiteRefusesIt() {
		// Arrange
		(IApplicationClient client, IServiceUrlBuilder urls) = Arrange();
		client.ExecutePostRequest(SelectUrl, Arg.Is<string>(body => body.Contains("\"ObjectData\"")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success":false,"errorInfo":{"message":"NotSupportedException for https://u:secret@sandbox/0"}}""");
		client.ExecutePostRequest(SelectUrl, Arg.Is<string>(body => !body.Contains("\"ObjectData\"")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success":true,"rows":[{"SysUserName":"Supervisor","SysUserType":4}]}""");

		// Act
		SavedPageSettingsRead read = new SavedPageSettingsReader(client, urls).Read("UsrTradeRequest_ListPage");

		// Assert
		read.Rows.Should().Equal([new SavedPageSettingsRow("Supervisor", false, null)],
			because: "the second select, without ObjectData, still names the owner");
		read.ObjectDataFailure.Should().Contain("NotSupportedException", because: "the site's refusal is passed on")
			.And.NotContain("secret", because: "the refusal goes into the answer's note, so credentials in it are redacted");
	}

	[TestCase(0, false, TestName = "Read_ShouldReadEveryRow_WhenThePageHasExactlyTheLimit")]
	[TestCase(1, true, TestName = "Read_ShouldSayItReadOnlyPart_WhenThePageHasMoreRowsThanTheLimit")]
	[Description("Review of f2512b159: the reader asks for one row past its limit, so a page with more saved rows is known to be read only in part.")]
	public void Read_ShouldKnowWhetherItReadEveryRow(int rowsPastTheLimit, bool truncated) {
		// Arrange
		(IApplicationClient client, IServiceUrlBuilder urls) = Arrange();
		string rows = string.Join(",", Enumerable.Range(0, SavedPageSettingsReader.MaxRows + rowsPastTheLimit)
			.Select(index => $"{{\"SysUserName\":\"User {index}\",\"SysUserType\":4}}"));
		client.ExecutePostRequest(SelectUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($"{{\"success\":true,\"rows\":[{rows}]}}");

		// Act
		SavedPageSettingsRead read = new SavedPageSettingsReader(client, urls).Read("UsrTradeRequest_ListPage");

		// Assert
		read.IsTruncated.Should().Be(truncated, because: "a cut-off read must never pass for a complete one");
		read.Rows.Should().HaveCount(SavedPageSettingsReader.MaxRows, because: "the limit bounds what one check reads");
		((string)client.ReceivedCalls().Single().GetArguments()[1]).Should()
			.Contain($"\"rowCount\":{SavedPageSettingsReader.MaxRows + 1}", because: "only one row more tells the two apart");
	}

	[Test]
	[Description("Nobody saved settings for the page: the probe stops after one select, before and after the save, and never reads the page.")]
	public void Probe_ShouldNotReadThePage_WhenNobodySavedSettings() {
		// Arrange
		Func<PageBundleInfo> noPageRead = () => throw new AssertionException("a page nobody saved settings for must not cost a get-page");

		// Act
		SavedListSettingsCheck check = SavedListSettingsProbe.Before(() => new SavedPageSettingsRead([], null), noPageRead);
		SavedListSettingsOutcome outcome = SavedListSettingsProbe.After(check, noPageRead, _ => null);

		// Assert
		outcome.Should().Be(SavedListSettingsOutcome.None, because: "nobody to name and nothing that failed");
	}

	[Test]
	[Description("With saved settings, the probe reads the page before the save and again after it, and reports what the save replaced.")]
	public void Probe_ShouldCompareThePageBeforeAndAfterTheSave() {
		// Act
		SavedListSettingsCheck check = SavedListSettingsProbe.Before(
			() => new SavedPageSettingsRead([new SavedPageSettingsRow("Supervisor", false, SupervisorBeforeTheFix)], null),
			PageBefore);
		SavedListSettingsOutcome outcome = SavedListSettingsProbe.After(check, PageAfter, _ => TradeRequestColumns);

		// Assert
		outcome.Report.Replaced.Should().ContainSingle(because: "Supervisor keeps the replaced column")
			.Which.Columns.Should().Equal(["PDS_UsrBestBid"], because: "it was on the list before the save and is not after it");
		outcome.Warning.Should().BeNull(because: "every read worked");
	}

	[Test]
	[Description("Review of 71c6919: a check that could not run names nobody, so it is a warning that says why, with credentials redacted, and the answer has no saved-list-settings; it never fails the save.")]
	public void Probe_ShouldReturnAWarning_WhenTheCheckCannotRun() {
		// Arrange
		SavedPageSettingsRead supervisor =
			new([new SavedPageSettingsRow("Supervisor", false, SupervisorBeforeTheFix)], null);

		// Act
		SavedListSettingsOutcome failedRead = SavedListSettingsProbe.After(
			SavedListSettingsProbe.Before(() => throw new InvalidOperationException("401 for http://u:secret@sandbox"),
				PageBefore),
			PageAfter, _ => TradeRequestColumns);
		SavedListSettingsOutcome unreadAfter = SavedListSettingsProbe.After(
			SavedListSettingsProbe.Before(() => supervisor, PageBefore), () => null, _ => TradeRequestColumns);
		SavedListSettingsOutcome unreadBefore = SavedListSettingsProbe.After(
			SavedListSettingsProbe.Before(() => supervisor, () => throw new InvalidOperationException("timeout")),
			PageAfter, _ => TradeRequestColumns);

		// Assert
		failedRead.Report.Should().BeNull(because: "a check whose select failed names nobody");
		failedRead.Warning.Should().StartWith(SavedListSettingsProbe.FailureWarningPrefix,
				because: "the warning says the saved settings could not be checked")
			.And.Contain("401", because: "it says why")
			.And.NotContain("secret", because: "credentials in the site's message are redacted");
		unreadAfter.Report.Should().BeNull(because: "nothing was compared");
		unreadAfter.Warning.Should().Be(
			SavedListSettingsProbe.FailureWarningPrefix + SavedListSettingsProbe.PageNotReadAfterSave,
			because: "the page after the save is what every comparison needs");
		unreadBefore.Report.Should().BeNull(
			because: "Supervisor's layout is only replaced, which needs the page before the save, so nobody is named");
		unreadBefore.Warning.Should().Be(SavedListSettingsProbe.PartialWarningPrefix + NotComparedTimeout,
			because: "the answer still has to say that whose layout keeps replaced columns was not looked up, and why");
	}

	private static string NotComparedTimeout =>
		string.Format(SavedListSettingsAnalyzer.NotComparedNoteFormat, "timeout");

	private static (IApplicationClient, IServiceUrlBuilder) Arrange() {
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urls = Substitute.For<IServiceUrlBuilder>();
		urls.Build(ServiceUrlBuilder.KnownRoute.Select).Returns(SelectUrl);
		return (client, urls);
	}
}
