using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using Clio.Package;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>
/// APD-21135: whose saved layout of a list a page write leaves broken ("Column not found") or on the columns it
/// replaced. The saved-settings shapes are the ones read from <c>SysProfileData</c> on a local Creatio on 20 Dec 2026
/// (a diff of the page, under the page's key) and the one the browser saves under a list's own key; the rules are the
/// ones the same stand's Freedom UI bundle applies. The page is a rehearsal's order list
/// before and after its 0.00 fix, from the Accelerator project's page snapshots.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class SavedListSettingsTests {

	private const string SelectUrl = "http://sandbox/0/DataService/json/SyncReply/SelectQuery";

	private static readonly ObjectColumns OrderColumns = new(new HashSet<string>(StringComparer.Ordinal) {
		"Id", "UsrName", "UsrAmount", "UsrDiscount", "UsrResponsible", "CreatedOn"
	});

	// The rehearsal of 20 Dec 2026: before the 0.00 fix the list showed the object's columns PDS_UsrAmount
	// and PDS_UsrDiscount; the fix replaced them on the list with page attributes UsrAmountShown and UsrDiscountShown.
	// The page still declares PDS_UsrAmount and PDS_UsrDiscount as row attributes.
	private static PageBundleInfo PageBefore() => Page(
		"""
		{"id":"1","code":"PDS_UsrName","path":"UsrName"},
		{"id":"2","code":"PDS_UsrAmount","path":"UsrAmount"},
		{"id":"3","code":"PDS_UsrDiscount","path":"UsrDiscount"},
		{"id":"4","code":"PDS_UsrResponsible","path":"UsrResponsible"}
		""",
		"""
		"PDS_UsrName":{"modelConfig":{"path":"PDS.UsrName"}},
		"PDS_UsrAmount":{"modelConfig":{"path":"PDS.UsrAmount"}},
		"PDS_UsrDiscount":{"modelConfig":{"path":"PDS.UsrDiscount"}},
		"PDS_UsrResponsible":{"modelConfig":{"path":"PDS.UsrResponsible"}}
		""");

	private static PageBundleInfo PageAfter() => Page(
		"""
		{"id":"1","code":"PDS_UsrName","caption":"Name"},
		{"id":"2","code":"UsrAmountShown","caption":"Amount"},
		{"id":"3","code":"UsrDiscountShown","caption":"Discount"},
		{"id":"4","code":"PDS_UsrResponsible","caption":"Responsible"}
		""",
		"""
		"PDS_UsrName":{"modelConfig":{"path":"PDS.UsrName"}},
		"PDS_UsrAmount":{"modelConfig":{"path":"PDS.UsrAmount"}},
		"PDS_UsrDiscount":{"modelConfig":{"path":"PDS.UsrDiscount"}},
		"UsrAmountShown":{},"UsrDiscountShown":{},
		"PDS_UsrResponsible":{"modelConfig":{"path":"PDS.UsrResponsible"}}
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
			{"dataSources":{"PDS":{"type":"crt.EntityDataSource","config":{"entitySchemaName":"UsrOrder"}}}}
			""")!.AsObject()
	};

	// The older shape (Cases_ListPage on the local stand): columns with code and path, sorting in the view model.
	// Saved before the 0.00 fix.
	private const string SupervisorBeforeTheFix = """
		{"name":"","schema":{"viewConfigDiff":[{"operation":"merge","name":"DataTable","values":{"columns":[
		  {"id":"1","code":"PDS_UsrName","path":"UsrName","width":200},
		  {"id":"2","code":"PDS_UsrAmount","path":"UsrAmount","width":120},
		  {"id":"4","code":"PDS_UsrResponsible","path":"UsrResponsible","width":150}]}}],
		 "viewModelConfig":{"attributes":{"ItemsSorting":{"value":[{"direction":"desc","columnName":"UsrAmount"}]}}},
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
		   {"viewMetadata":{"id":"3","code":"PDS_UsrDiscount"},"modelMetadata":{"type":"default","path":"UsrDiscount","name":"UsrDiscount"}}]}}}}],
		 "viewModelConfig":{},"modelConfig":{}}}
		""";

	private static string DesignSettings(params string[] columns) => """
		{"name":"","schema":{"viewConfigDiff":[{"operation":"merge","name":"DataTable",
		 "values":{"_designOptions":{"designSettings":{"columns":[
		   {"modelMetadata":{"name":"Id","path":"Id"}},
		   {"viewMetadata":{"id":"1","code":"PDS_UsrName"},"modelMetadata":{"type":"default","path":"UsrName","name":"UsrName"}}
		""" + string.Concat(columns.Select(column => "," + column)) + """
		]}}}}],"viewModelConfig":{},"modelConfig":{}}}
		""";

	// What the browser saves under a list's own key, UsrOrder_ListPage__DataTable: the design settings themselves, with
	// no diff of the page around them. The shape is the row Creatio 10.2.1119 saved after a column resize (24 Dec 2026).
	private static string OwnKeyDesignSettings(params string[] columns) => """
		{"columns":[
		  {"viewModelMetadata":{"attributeName":"PDS_Id"},"modelMetadata":{"name":"Id","path":"Id"}},
		  {"viewMetadata":{"id":"1","code":"PDS_UsrName","caption":"#ResourceString(PDS_UsrName)#","dataValueType":1,"width":344},"modelMetadata":{"type":"default","path":"UsrName","name":"UsrName"}}
		""" + string.Concat(columns.Select(column => "," + column)) + """
		],"sorting":[{"direction":"desc","columnCode":"PDS_UsrGoneSort"}],"resources":{"localizableStrings":{}}}
		""";

	private const string ReplacedAmount =
		"""{"viewMetadata":{"id":"2","code":"PDS_UsrAmount"},"modelMetadata":{"type":"default","path":"UsrAmount","name":"UsrAmount"}}""";

	private const string GoneOldPrice =
		"""{"viewMetadata":{"id":"7","code":"PDS_UsrOldPrice"},"modelMetadata":{"type":"default","path":"UsrOldPrice","name":"UsrOldPrice"}}""";

	private static SavedPageSettingsRow OwnKeyRow(string listKey, params string[] columns) =>
		new("Supervisor", false, OwnKeyDesignSettings(columns), ListKey: listKey);

	private const string UserAddedCreatedOn =
		"""{"viewMetadata":{"id":"9","code":"PDS_CreatedOn"},"modelMetadata":{"type":"default","path":"CreatedOn","name":"CreatedOn"}}""";

	private static SavedListSettingsReport Analyze(params SavedPageSettingsRow[] rows) =>
		SavedListSettingsAnalyzer.Analyze(new SavedPageSettingsRead(rows, null), PageBefore(), null, PageAfter(),
			_ => OrderColumns);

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
	[Description("The rehearsal's case: Supervisor's layout, saved before the 0.00 fix, keeps PDS_UsrAmount, which the fix replaced on the list with UsrAmountShown. The page still builds that column, so it is not broken: Supervisor keeps the old column and misses the new one.")]
	public void Analyze_ShouldPutTheRehearsalReplaceInReplaced() {
		// Act
		SavedListSettingsReport report = Analyze(new SavedPageSettingsRow("Supervisor", false, SupervisorBeforeTheFix));

		// Assert
		report.Should().NotBeNull(because: "Supervisor's layout keeps a column this save took off the list");
		report.Replaced.Should().ContainSingle(because: "one owner and one list are affected").Which.Should().BeEquivalentTo(
			new SavedListSettingsOwner("Supervisor", "user", "DataTable", ["PDS_UsrAmount"]),
			because: "the column was on the list before this save and is not after it");
		report.Broken.Should().BeNull(
			because: "the page still declares PDS_UsrAmount as a row attribute and UsrAmount is still a column of the object");
		report.Note.Should().Be(string.Join(" ", SavedListSettingsAnalyzer.ReplacedNote,
			SavedListSettingsAnalyzer.FixNote, SavedListSettingsAnalyzer.NobodyChangedNote),
			because: "a report with only replaced owners explains replaced, the fix and that nothing was changed");
		report.Note.Should().StartWith(
			"The people in replaced set up this list their own way before this change (they sorted it, resized it or "
			+ "picked its columns), so they still see the old columns instead of the new ones. Each of them gets the "
			+ "current list by opening the list's settings and choosing \"Restore default settings\", with the folder "
			+ "selected if they set up the list for one folder; for a role, an administrator saves the role's default "
			+ "layout again.",
			because: "this is the text the agent passes on, as the AI Accelerator PR session approved it on 21 Dec 2026, "
				+ "and a folder's layout is only reset with the folder selected");
	}

	[Test]
	[Description("A role's defaults in the newer shape: the replaced column is named, and the primary column saved without a code ({name: Id, path: Id}) is in neither list.")]
	public void Analyze_ShouldNameTheRole_AndLeaveThePrimaryColumnOut() {
		// Act
		SavedListSettingsReport report = Analyze(new SavedPageSettingsRow("All employees", true, AllEmployeesBeforeTheFix));

		// Assert
		report.Replaced.Should().ContainSingle(because: "the role's defaults keep PDS_UsrDiscount, which this save replaced")
			.Which.Should().BeEquivalentTo(
				new SavedListSettingsOwner("All employees", "role", "DataTable", ["PDS_UsrDiscount"]),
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
	[Description("An aggregated column a user added (\"Number of activities\") is saved on a backward reference, [Activity:UsrOrder].Id, which the browser builds; it is in neither list, even though no object column is named [Activity:UsrOrder].")]
	public void Analyze_ShouldNameNobody_ForAnAggregatedColumnAUserAdded() {
		// Arrange
		string layout = DesignSettings("""
			{"viewMetadata":{"id":"9","code":"NumberOfActivities"},
			 "modelMetadata":{"type":"aggregation","name":"NumberOfActivities","path":"[Activity:UsrOrder].Id",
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
			"""{"viewMetadata":{"id":"8","code":"UsrAmountText"}}""",
			UserAddedCreatedOn);

		// Act
		SavedListSettingsReport report = Analyze(new SavedPageSettingsRow("Supervisor", false, layout));

		// Assert
		report.Broken.Should().ContainSingle(because: "one owner and one list are affected").Which.Should().BeEquivalentTo(
			new SavedListSettingsOwner("Supervisor", "user", "DataTable", ["PDS_UsrOldPrice", "UsrAmountText"]),
			options => options.WithStrictOrdering(),
			because: "UsrOldPrice is no longer an object column and UsrAmountText has no row attribute, while CreatedOn is built from its path");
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
			"""{"id":"4","code":"PDS_UsrResponsible","path":"UsrResponsible","width":150}""",
			"""{"id":"4","code":"PDS_UsrResponsible","path":"UsrResponsible","width":150},{"id":"9","code":"PDS_CreatedOn","path":"CreatedOn","width":90}""");

		// Act
		SavedListSettingsReport report = Analyze(new SavedPageSettingsRow("Supervisor", false, layout));

		// Assert
		report.Broken.Should().ContainSingle(because: "Supervisor's layout names a column the list cannot show")
			.Which.Should().BeEquivalentTo(
				new SavedListSettingsOwner("Supervisor", "user", "DataTable", ["PDS_CreatedOn"]),
				because: "the page declares no PDS_CreatedOn and the older shape's own path builds none, although CreatedOn is an object column");
		report.Replaced.Should().ContainSingle(because: "the same layout still keeps the replaced PDS_UsrAmount")
			.Which.Columns.Should().Equal(["PDS_UsrAmount"], because: "broken and replaced are told apart per column");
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
			_ => OrderColumns);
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
			.Which.Columns.Should().Equal(["PDS_UsrDiscount", "PDS_UsrAmount"], because: "both rows' columns are merged");
	}

	[TestCase("DataTable", TestName = "Analyze_ShouldReadALayoutUnderTheListsOwnKey")]
	[TestCase("DataTable__Folder__7f1c1a52-6a5e-4f0e-8a56-2f1f6c1f0a11",
		TestName = "Analyze_ShouldReadALayoutSavedForOneFolder")]
	[Description("QA of APD-21135: the browser saves a layout under <Page>__<List>, with __Folder__<Id> after it for one folder, as the design settings themselves. The replaced and the broken column in it are named just as in a diff of the page, and its sorting is not judged.")]
	public void Analyze_ShouldReadALayoutUnderAListsOwnKey(string listKey) {
		// Act
		SavedListSettingsReport report = Analyze(OwnKeyRow(listKey, ReplacedAmount, GoneOldPrice, UserAddedCreatedOn));

		// Assert
		report.Should().NotBeNull(because: "the owner still sees the column this save took off the list");
		report.Replaced.Should().ContainSingle(because: "one owner and one list are affected").Which.Should().BeEquivalentTo(
			new SavedListSettingsOwner("Supervisor", "user", "DataTable", ["PDS_UsrAmount"]),
			because: "the column was on the list before this save, and the owner is named under the list's name on the page");
		report.Broken.Should().ContainSingle(because: "one owner and one list are affected").Which.Should().BeEquivalentTo(
			new SavedListSettingsOwner("Supervisor", "user", "DataTable", ["PDS_UsrOldPrice"]),
			because: "UsrOldPrice is no longer an object column; CreatedOn still is, and the browser drops a stale sort");
	}

	[Test]
	[Description("A layout saved in a selection window is reported only for the columns this save replaced: the browser gives that page its object and some row attributes as the window opens, so the saved page does not tell which columns are broken there.")]
	public void Analyze_ShouldNotJudgeBroken_ForALayoutOfASelectionWindow() {
		// Arrange
		SavedPageSettingsRow underTheListsKey = OwnKeyRow("DataTable__UsrOrder", ReplacedAmount, GoneOldPrice);
		SavedPageSettingsRow underThePagesKey = new("Manager", false,
			DesignSettings(ReplacedAmount, GoneOldPrice), WindowObject: "UsrOrder");

		// Act
		SavedListSettingsReport report = Analyze(underTheListsKey, underThePagesKey);

		// Assert
		report.Broken.Should().BeNull(because: "a guess would send the owner to reset a layout that works");
		report.Replaced.Should().BeEquivalentTo([
			new SavedListSettingsOwner("Supervisor", "user", "DataTable", ["PDS_UsrAmount"]),
			new SavedListSettingsOwner("Manager", "user", "DataTable", ["PDS_UsrAmount"])
		], because: "the column was on the list before this save in the window as well");
	}

	[TestCase("OldBidsList", TestName = "Analyze_ShouldIgnoreALayoutOfAListThePageDoesNotHave")]
	[TestCase("DataTable2", TestName = "Analyze_ShouldIgnoreALayoutOfAListWhoseNameOnlyStartsTheSame")]
	[TestCase("datatable", TestName = "Analyze_ShouldIgnoreALayoutOfAListNamedInAnotherCase")]
	[Description("A row under <Page>__<something> that is no list of the page names nobody.")]
	public void Analyze_ShouldIgnoreAKeyThatIsNoListOfThePage(string listKey) {
		// Act
		SavedListSettingsReport report = Analyze(OwnKeyRow(listKey, ReplacedAmount, GoneOldPrice));

		// Assert
		report.Should().BeNull(because: "the page shows no list these settings apply to");
	}

	[Test]
	[Description("The browser keeps only ASCII letters, digits and underscores of a list's name in its key, so two lists can share a key and both are named, as the page names them. A key of a list whose name starts with another list's is never read as the other list's selection window.")]
	public void Analyze_ShouldMatchAListByItsNameInTheKey() {
		// Arrange
		string[] lists = ["DataTable", "DataTable__Archive", "Bids-list \u0456", "Bidslist"];

		// Act
		SavedListSettingsReport report = SavedListSettingsAnalyzer.Analyze(
			new SavedPageSettingsRead([
				OwnKeyRow("DataTable__Archive", ReplacedAmount) with { Owner = "Archive owner" },
				OwnKeyRow("DataTable__Archive__Folder__7f1c1a52", GoneOldPrice) with { Owner = "Archive folder owner" },
				OwnKeyRow("Bidslist", ReplacedAmount) with { Owner = "Bids owner" }
			], null), WithLists(PageBefore(), lists), null, WithLists(PageAfter(), lists), _ => OrderColumns);

		// Assert
		report.Replaced.Select(owner => (owner.Owner, owner.List)).Should().BeEquivalentTo([
			("Archive owner", "DataTable__Archive"), ("Bids owner", "Bids-list \u0456"), ("Bids owner", "Bidslist")
		], because: "Bidslist is the key of both lists, and the archive's key is not DataTable's");
		report.Broken.Select(owner => (owner.Owner, owner.List)).Should().Equal(
			[("Archive folder owner", "DataTable__Archive")],
			because: "a folder's layout belongs to the archive as well, and is judged for broken columns");
	}

	[Test]
	[Description("The browser shows a layout under the list's own key, the owner's or else a role's, and one from an earlier version under the page's key only without them: an older layout nobody sees any more names nobody.")]
	public void Analyze_ShouldIgnoreAnOlderLayout_WhenANewerOneIsShownInstead() {
		// Arrange
		SavedPageSettingsRow older = new("Supervisor", false, AllEmployeesBeforeTheFix);
		SavedPageSettingsRow olderRole = older with { Owner = "All employees", IsRole = true };
		SavedPageSettingsRow own = OwnKeyRow("DataTable", ReplacedAmount);
		SavedPageSettingsRow currentRole = OwnKeyRow("DataTable") with { Owner = "All employees", IsRole = true };

		// Act
		SavedListSettingsReport ownNewer = Analyze(older, own);
		SavedListSettingsReport roleNewer = Analyze(older, olderRole, currentRole);
		SavedListSettingsReport stillShown = Analyze(older, olderRole, own with { Owner = "Manager" },
			OwnKeyRow("DataTable__Folder__7f1c1a52") with { IsRole = true });

		// Assert
		ownNewer.Replaced.Should().ContainSingle(because: "one owner and one list are affected")
			.Which.Columns.Should().Equal(["PDS_UsrAmount"], because: "only the owner's newer layout is shown");
		roleNewer.Should().BeNull(because: "the role's current layout is shown to both, and it has no replaced column");
		stillShown.Replaced.Select(owner => (owner.Owner, string.Join(",", owner.Columns))).Should().Equal([
			("Supervisor", "PDS_UsrDiscount"), ("All employees", "PDS_UsrDiscount"), ("Manager", "PDS_UsrAmount")
		], because: "another user's layout and a folder's do not replace an older general one");
	}

	[TestCase(false, TestName = "Analyze_ShouldIgnoreAnOlderWindowLayout_WhenTheOwnersNewerOneIsShown")]
	[TestCase(true, TestName = "Analyze_ShouldIgnoreAnOlderWindowLayout_WhenARolesNewerOneIsShown")]
	[Description("Review of clio#2215: in a selection window the browser looks under <Page>__<List>__<Object> first and uses the older Schema__<Page>__<Object> only without it, so the older one names nobody there either.")]
	public void Analyze_ShouldIgnoreAnOlderWindowLayout_WhenANewerOneIsShownInstead(bool newerIsRoles) {
		// Arrange
		SavedPageSettingsRow older = new("Supervisor", false, DesignSettings(ReplacedAmount), WindowObject: "UsrOrder");
		SavedPageSettingsRow newer = OwnKeyRow("DataTable__UsrOrder") with {
			Owner = newerIsRoles ? "All employees" : "Supervisor", IsRole = newerIsRoles
		};

		// Act
		SavedListSettingsReport superseded = Analyze(older, newer);
		SavedListSettingsReport stillShown = Analyze(older, newer with { ListKey = "DataTable__Contact" },
			newer with { ListKey = "DataTable" });

		// Assert
		superseded.Should().BeNull(because: "the newer layout is shown, and it has no replaced column");
		stillShown.Replaced.Should().ContainSingle(because: "the owner's older layout of this window is still shown")
			.Which.Owner.Should().Be("Supervisor",
				because: "a layout for another object's window or for the page's own list is not used in this window");
	}

	[TestCase("not json", TestName = "Analyze_ShouldCheckTheOthers_WhenARowIsNoJson")]
	[TestCase("""{"columns":[],"columns":[]}""", TestName = "Analyze_ShouldCheckTheOthers_WhenARowRepeatsAProperty")]
	[TestCase("""{"columns":[{"viewMetadata":{"code":"\ud800"}}]}""",
		TestName = "Analyze_ShouldCheckTheOthers_WhenARowHasABrokenSurrogatePair")]
	[Description("Data that cannot be read leaves out only its own row, under either key: the other owners are still checked, and the row's owner is named as unchecked.")]
	public void Analyze_ShouldCheckTheOtherOwners_WhenOneRowCannotBeRead(string designSettings) {
		// Arrange
		string diff = $$$$"""{"schema":{"viewConfigDiff":[{"name":"DataTable","values":{"_designOptions":{"designSettings":{{{{designSettings}}}}}}}]}}""";

		// Act
		SavedListSettingsReport report = Analyze(
			new SavedPageSettingsRow("Unreadable list", false, designSettings, ListKey: "DataTable"),
			new SavedPageSettingsRow("Unreadable page", true, diff),
			new SavedPageSettingsRow("Unreadable page", true, diff, WindowObject: "UsrOrder"),
			OwnKeyRow("DataTable", ReplacedAmount));

		// Assert
		report.Replaced.Should().ContainSingle(because: "one person's row must not turn the check off for everybody")
			.Which.Owner.Should().Be("Supervisor", because: "this layout keeps the replaced column");
		report.Broken.Should().BeNull(because: "nothing was read from the other rows");
		report.UncheckedOwners.Should().Equal(["Unreadable list", "Unreadable page (role)"],
			because: "clio does not know what these owners see, and each is named once");
		report.Note.Should().Be($"{SavedListSettingsAnalyzer.ReplacedNote} {SavedListSettingsAnalyzer.UnreadableNote} "
			+ $"{SavedListSettingsAnalyzer.FixNote} {SavedListSettingsAnalyzer.NobodyChangedNote}",
			because: "the note says why these owners are unchecked and what they can do");
	}

	[Test]
	[Description("An unreadable row is reported on its own as well, but only when the browser could show a layout from it: not for a key of no list on the page, an older layout every list has a newer one instead of, or a page without lists.")]
	public void Analyze_ShouldNameTheOwnerOfAnUnreadableRow_OnlyWhenItsLayoutCanBeShown() {
		// Arrange
		SavedPageSettingsRow pagesKey = new("Supervisor", false, "not json");
		SavedPageSettingsRow otherList = pagesKey with { ListKey = "OldBidsList" };

		// Act
		SavedListSettingsReport shown = Analyze(pagesKey);
		SavedListSettingsReport notShown = Analyze(pagesKey, otherList, OwnKeyRow("DataTable"));
		SavedListSettingsReport noLists = SavedListSettingsAnalyzer.Analyze(new SavedPageSettingsRead([pagesKey], null),
			PageBefore(), null, WithLists(PageAfter(), []), _ => OrderColumns);

		// Assert
		shown.UncheckedOwners.Should().Equal(["Supervisor"], because: "nobody can tell what this owner sees");
		shown.Replaced.Should().BeNull(because: "nothing was read");
		notShown.Should().BeNull(because: "the list shows the owner's newer layout, and the page has no other list");
		noLists.Should().BeNull(because: "a page without lists shows no saved layout");
	}

	[Test]
	[Description("Saved layouts that match the page, rows of another shape or without data and a list that is gone from the page give no report.")]
	public void Analyze_ShouldReportNothing_WhenNoSavedLayoutIsBrokenOrReplaced() {
		// Arrange
		string current = DesignSettings("""{"viewMetadata":{"id":"2","code":"UsrAmountShown"}}""");
		string goneList = SupervisorBeforeTheFix.Replace("\"name\":\"DataTable\"", "\"name\":\"OldBidsList\"")
			.Replace("\"ItemsSorting\"", "\"OldBidsSorting\"");

		// Act
		SavedListSettingsReport report = Analyze(
			new SavedPageSettingsRow("Supervisor", false, current),
			new SavedPageSettingsRow("Manager", false, goneList),
			new SavedPageSettingsRow("Shapeless", false, """{"schema":{"viewModelConfig":"x","viewConfigDiff":[{"name":"DataTable","values":{"_designOptions":5}}]}}"""),
			new SavedPageSettingsRow("Empty", false, null),
			OwnKeyRow("DataTable", UserAddedCreatedOn),
			new SavedPageSettingsRow("Shapeless", false, """{"columns":{"viewMetadata":5}}""", ListKey: "DataTable"),
			new SavedPageSettingsRow("Array", false, "[]", ListKey: "DataTable"),
			new SavedPageSettingsRow("Empty", false, null, ListKey: "DataTable"));

		// Assert
		report.Should().BeNull(because: "a report that names nobody would be noise on every page write");
	}

	[Test]
	[Description("With the object's columns unknown, a saved column with its own path is not judged, so a guess never reports a working column as broken.")]
	public void Analyze_ShouldNotJudgeAColumnWithItsOwnPath_WhenTheObjectsColumnsAreUnknown() {
		// Arrange
		string layout = DesignSettings(
			"""{"viewMetadata":{"id":"7","code":"PDS_UsrOldPrice"},"modelMetadata":{"type":"default","path":"UsrOldPrice","name":"UsrOldPrice"}}""",
			"""{"viewMetadata":{"id":"8","code":"UsrAmountText"}}""");

		// Act
		SavedListSettingsReport report = SavedListSettingsAnalyzer.Analyze(
			new SavedPageSettingsRead([new SavedPageSettingsRow("Supervisor", false, layout)], null),
			PageBefore(), null, PageAfter(), _ => null);

		// Assert
		report.Broken.Should().ContainSingle(because: "one owner has a column the list cannot show")
			.Which.Columns.Should().Equal(["UsrAmountText"],
				because: "a column without a row attribute is broken whatever the object has, and one with its own path is not judged");
	}

	[Test]
	[Description("Review of 71c6919: without the page as it was before the save, a report that names somebody says why the comparison was skipped, and a check that would name nobody gives no report.")]
	public void Analyze_ShouldSayWhy_WhenThePageBeforeTheSaveIsUnknown() {
		// Arrange
		string brokenLayout = DesignSettings("""{"viewMetadata":{"id":"8","code":"UsrAmountText"}}""");

		// Act
		SavedListSettingsReport nobody = SavedListSettingsAnalyzer.Analyze(
			new SavedPageSettingsRead([new SavedPageSettingsRow("Supervisor", false, SupervisorBeforeTheFix)], null),
			null, "timeout", PageAfter(), _ => OrderColumns);
		SavedListSettingsReport somebody = SavedListSettingsAnalyzer.Analyze(
			new SavedPageSettingsRead([new SavedPageSettingsRow("Supervisor", false, brokenLayout)], null),
			null, "timeout", PageAfter(), _ => OrderColumns);

		// Assert
		nobody.Should().BeNull(
			because: "the answer has no saved-list-settings field when it would name nobody; the probe puts the reason in warnings");
		somebody.Broken.Should().ContainSingle(because: "a broken column is found without the page before the save")
			.Which.Columns.Should().Equal(["UsrAmountText"], because: "UsrAmountText has no row attribute");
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
			PageAfter(), _ => OrderColumns);
		SavedListSettingsReport uncheckedReport = SavedListSettingsAnalyzer.Analyze(uncheckedOwner, null, null, null, _ => null);
		SavedListSettingsOutcome nobodyOutcome = SavedListSettingsProbe.After(
			SavedListSettingsProbe.Before(() => nobody, PageBefore), PageAfter, _ => OrderColumns);
		SavedListSettingsOutcome noRowsOutcome = SavedListSettingsProbe.After(
			SavedListSettingsProbe.Before(() => new SavedPageSettingsRead([], null, IsTruncated: true), PageBefore),
			PageAfter, _ => OrderColumns);

		// Assert
		replacedReport.Note.Should().Contain(SavedListSettingsAnalyzer.TruncatedNote,
			because: "other affected people may be among the rows that were not read");
		uncheckedReport.Note.Should().EndWith(SavedListSettingsAnalyzer.TruncatedNote,
			because: "the unchecked owners are not all the owners either");
		noRowsOutcome.Report.Should().BeNull(because: "no row read holds a layout of this page");
		noRowsOutcome.Warning.Should().Be(nobodyOutcome.Warning,
			because: "this page's layouts can be among the rows that were not read");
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
	[Description("Where the site refuses ObjectData, only the key tells a list's layout from the other settings the browser keeps under <Page>__, such as the filter panel's: a row under a list's own key is named as unchecked only when the page has that list, and nobody else is.")]
	public void Probe_ShouldNameUncheckedOwnersOfThePagesListsOnly_WhenTheSavedSettingsCannotBeRead() {
		// Arrange
		const string refusal = "SelectQuery failed: NotSupportedException";
		SavedPageSettingsRow pagesKey = new("Supervisor", false, null);
		SavedPageSettingsRow folderLayout = new("Manager", false, null, ListKey: "DataTable__Folder__7f1c1a52");
		SavedPageSettingsRow filterState = new("Filter user", false, null, ListKey: "FilterBuilder_State");
		Func<PageBundleInfo> noPageRead = () => throw new AssertionException("nothing is compared with the page before the save");

		// Act
		SavedListSettingsOutcome somebody = SavedListSettingsProbe.After(
			SavedListSettingsProbe.Before(
				() => new SavedPageSettingsRead([pagesKey, folderLayout, filterState], refusal), noPageRead),
			PageAfter, _ => OrderColumns);
		SavedListSettingsOutcome nobody = SavedListSettingsProbe.After(
			SavedListSettingsProbe.Before(() => new SavedPageSettingsRead([filterState], refusal), noPageRead),
			PageAfter, _ => OrderColumns);

		// Assert
		somebody.Report.UncheckedOwners.Should().Equal(["Supervisor", "Manager"],
			because: "the filter panel's state is no layout, so its owner has nothing to restore");
		somebody.Report.Note.Should().Contain("with the folder selected if they set up the list for one folder",
			because: "restoring the general layout would leave the folder's as it is");
		somebody.Warning.Should().BeNull(because: "the note already says the settings could not be read");
		nobody.Should().Be(SavedListSettingsOutcome.None, because: "nobody saved a layout, and nothing failed");
	}

	[Test]
	[Description("The reader asks SysProfileData for the page's settings with ObjectData, and tells roles from users by the owner's unit type.")]
	public void Read_ShouldTellRolesFromUsers() {
		// Arrange
		(IApplicationClient client, IServiceUrlBuilder urls) = Arrange();
		client.ExecutePostRequest(SelectUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""
				{"success":true,"rows":[
				 {"Key":"Schema__UsrOrder_ListPage","SysUserName":"Supervisor","SysUserType":4,"ContactName":"","ObjectData":"{}"},
				 {"Key":"Schema__UsrOrder_ListPage","SysUserName":"All employees","SysUserType":6,"ContactName":"","ObjectData":"{}"},
				 {"Key":"Schema__UsrOrder_ListPage","SysUserName":"","SysUserType":null,"ContactName":"Old user","ObjectData":null},
				 {"Id":"6f0f7e52-1c1a-4d3e-9b55-0c1105e00001","Key":"Schema__UsrOrder_ListPage","SysUserName":"","ContactName":"","ObjectData":"{}"}]}
				""");

		// Act
		SavedPageSettingsRead read = new SavedPageSettingsReader(client, urls).Read("UsrOrder_ListPage");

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
			.And.Contain("\"ObjectData\"", because: "the saved layout is what gets compared");
	}

	[Test]
	[Description("QA of APD-21135: one select asks for the page's key, its selection-window keys and its lists' own keys. The site may match an underscore with any character and ignore case, so another page's rows that come back are dropped, as are other settings kept under <Page>__, and each row says which kind of key it was saved under.")]
	public void Read_ShouldReadThePagesKeyAndItsListsOwnKeys() {
		// Arrange
		const string noColumns = """{"columns":[]}""";
		(IApplicationClient client, IServiceUrlBuilder urls) = Arrange();
		string[] keys = [
			"Schema__UsrOrder_ListPage", "Schema__UsrOrder_ListPage__UsrOrder", "UsrOrder_ListPage__DataTable",
			"UsrOrder_ListPage__DataTable__Folder__7f1c1a52", "UsrOrder_ListPage__DataTable__UsrOrder",
			"USRORDER_LISTPAGE__DataTable",
			"UsrOrderXListPage__DataTable", "Schema__UsrOrderXListPage__UsrOrder", "UsrOrder_ListPageXYDataTable",
			"SchemaXYUsrOrder_ListPage"
		];
		string rows = string.Join(",", keys.Select((key, index) =>
				$$"""{"Key":"{{key}}","SysUserName":"User {{index}}","SysUserType":4,"ObjectData":"{\"columns\":[]}"}""")
			.Append("""{"Key":"UsrOrder_ListPage__FilterBuilder_State","SysUserName":"Filter user","SysUserType":4,"ObjectData":"{\"items\":[]}"}""")
			.Append("""{"Key":"UsrOrder_ListPage__FilterBuilder_Visible","SysUserName":"Filter user","SysUserType":4,"ObjectData":"true"}"""));
		client.ExecutePostRequest(SelectUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($"{{\"success\":true,\"rows\":[{rows}]}}");

		// Act
		SavedPageSettingsRead read = new SavedPageSettingsReader(client, urls).Read("UsrOrder_ListPage");

		// Assert
		read.Rows.Should().Equal([
			new SavedPageSettingsRow("User 0", false, noColumns),
			new SavedPageSettingsRow("User 1", false, noColumns, WindowObject: "UsrOrder"),
			new SavedPageSettingsRow("User 2", false, noColumns, ListKey: "DataTable"),
			new SavedPageSettingsRow("User 3", false, noColumns, ListKey: "DataTable__Folder__7f1c1a52"),
			new SavedPageSettingsRow("User 4", false, noColumns, ListKey: "DataTable__UsrOrder"),
			new SavedPageSettingsRow("User 5", false, noColumns, ListKey: "DataTable")
		], because: "the other rows belong to another page, to no list, or hold the filter panel's settings");
		JsonNode query = JsonNode.Parse((string)client.ReceivedCalls().Single().GetArguments()[1])!;
		query["columns"]!["items"]!.AsObject().Select(column => column.Key).Should().Contain("Key",
			because: "a row without its key cannot be told from another page's and is dropped");
		JsonNode filters = query["filters"]!;
		filters["logicalOperation"]!.GetValue<int>().Should().Be(1, because: "a row has only one of the keys");
		filters["items"]!.AsObject().Select(item => (
				item.Value!["comparisonType"]!.GetValue<int>(),
				item.Value["rightExpression"]!["parameter"]!["value"]!.GetValue<string>()))
			.Should().Equal([
				(EqualComparisonType, "Schema__UsrOrder_ListPage"),
				(SelectQueryHelper.StartWithComparisonType, "Schema__UsrOrder_ListPage__"),
				(SelectQueryHelper.StartWithComparisonType, "UsrOrder_ListPage__")
			], because: "the page's own key is exact, and what follows the page name in the other two is not known in advance");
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
			.Returns("""
				{"success":true,"rows":[
				 {"Key":"Schema__UsrOrder_ListPage","SysUserName":"Supervisor","SysUserType":4},
				 {"Key":"UsrOrder_ListPage__DataTable","SysUserName":"Manager","SysUserType":4}]}
				""");

		// Act
		SavedPageSettingsRead read = new SavedPageSettingsReader(client, urls).Read("UsrOrder_ListPage");

		// Assert
		read.Rows.Should().Equal([
			new SavedPageSettingsRow("Supervisor", false, null),
			new SavedPageSettingsRow("Manager", false, null, ListKey: "DataTable")
		], because: "the second select, without ObjectData, still names the owners under either key");
		read.ObjectDataFailure.Should().Contain("NotSupportedException", because: "the site's refusal is passed on")
			.And.NotContain("secret", because: "the refusal goes into the answer's note, so credentials in it are redacted");
	}

	[TestCase(null)]
	[TestCase(" ")]
	[Description("Without a page name there is nothing to look up, and a key that starts with the separator would match other pages' rows.")]
	public void Read_ShouldAskNothing_WhenThereIsNoPageName(string pageName) {
		// Arrange
		(IApplicationClient client, IServiceUrlBuilder urls) = Arrange();

		// Act
		SavedPageSettingsRead read = new SavedPageSettingsReader(client, urls).Read(pageName);

		// Assert
		read.Rows.Should().BeEmpty(because: "no page has these settings");
		client.ReceivedCalls().Should().BeEmpty(because: "the select would return rows of other pages");
	}

	[TestCase(0, false, TestName = "Read_ShouldReadEveryRow_WhenThePageHasExactlyTheLimit")]
	[TestCase(1, true, TestName = "Read_ShouldSayItReadOnlyPart_WhenThePageHasMoreRowsThanTheLimit")]
	[Description("Review of f2512b159: the reader asks for one row past its limit, so a page with more saved rows is known to be read only in part.")]
	public void Read_ShouldKnowWhetherItReadEveryRow(int rowsPastTheLimit, bool truncated) {
		// Arrange
		(IApplicationClient client, IServiceUrlBuilder urls) = Arrange();
		string rows = string.Join(",", Enumerable.Range(0, SavedPageSettingsReader.MaxRows + rowsPastTheLimit)
			.Select(index => $"{{\"Key\":\"UsrOrder_ListPage__DataTable\",\"SysUserName\":\"User {index}\",\"SysUserType\":4}}"));
		client.ExecutePostRequest(SelectUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns($"{{\"success\":true,\"rows\":[{rows}]}}");

		// Act
		SavedPageSettingsRead read = new SavedPageSettingsReader(client, urls).Read("UsrOrder_ListPage");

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
		SavedListSettingsOutcome outcome = SavedListSettingsProbe.After(check, PageAfter, _ => OrderColumns);

		// Assert
		outcome.Report.Replaced.Should().ContainSingle(because: "Supervisor keeps the replaced column")
			.Which.Columns.Should().Equal(["PDS_UsrAmount"], because: "it was on the list before the save and is not after it");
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
			PageAfter, _ => OrderColumns);
		SavedListSettingsOutcome unreadAfter = SavedListSettingsProbe.After(
			SavedListSettingsProbe.Before(() => supervisor, PageBefore), () => null, _ => OrderColumns);
		SavedListSettingsOutcome unreadBefore = SavedListSettingsProbe.After(
			SavedListSettingsProbe.Before(() => supervisor, () => throw new InvalidOperationException("timeout")),
			PageAfter, _ => OrderColumns);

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

	// The page with its list repeated under each name.
	private static PageBundleInfo WithLists(PageBundleInfo page, params string[] names) {
		JsonArray items = page.ViewConfig[0]!["items"]!.AsArray();
		JsonNode list = items[0]!;
		items.Clear();
		foreach (string name in names) {
			JsonNode copy = list.DeepClone();
			copy["name"] = name;
			items.Add(copy);
		}
		return page;
	}

	private const int EqualComparisonType = 3;

	private static string NotComparedTimeout =>
		string.Format(SavedListSettingsAnalyzer.NotComparedNoteFormat, "timeout");

	private static (IApplicationClient, IServiceUrlBuilder) Arrange() {
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urls = Substitute.For<IServiceUrlBuilder>();
		urls.Build(ServiceUrlBuilder.KnownRoute.Select).Returns(SelectUrl);
		return (client, urls);
	}
}
