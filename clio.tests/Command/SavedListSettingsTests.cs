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
		SavedListSettingsAnalyzer.Analyze(new SavedPageSettingsRead(rows, null), PageBefore(), PageAfter(),
			_ => TradeRequestColumns);

	[Test]
	[Description("The rehearsal's case: Supervisor's layout, saved before the 0.00 fix, keeps PDS_UsrBestBid, which the fix replaced on the list with UsrBestBidShown. The page still builds that column, so it is not broken: Supervisor keeps the old column and misses the new one.")]
	public void Analyze_ShouldPutTheRehearsalReplaceInReplaced() {
		// Act
		SavedListSettingsReport report = Analyze(new SavedPageSettingsRow("Supervisor", false, SupervisorBeforeTheFix));

		// Assert
		report.Should().NotBeNull();
		report.Replaced.Should().ContainSingle().Which.Should().BeEquivalentTo(
			new SavedListSettingsOwner("Supervisor", "user", "DataTable", ["PDS_UsrBestBid"]),
			because: "the column was on the list before this save and is not after it");
		report.Broken.Should().BeNull(
			because: "the page still declares PDS_UsrBestBid as a row attribute and UsrBestBid is still a column of the object");
		report.Note.Should().Be(string.Join(" ", SavedListSettingsAnalyzer.ReplacedNote,
			SavedListSettingsAnalyzer.FixNote, SavedListSettingsAnalyzer.NobodyChangedNote));
		// The text the agent passes on, as the AI Accelerator PR session approved it on 21 Dec 2026.
		report.Note.Should().StartWith(
			"The people in replaced set up this list their own way before this change (they sorted it, resized it or "
			+ "picked its columns), so they still see the old columns instead of the new ones. Each of them gets the "
			+ "current list by opening the list's settings and choosing \"Restore default settings\"; for a role, an "
			+ "administrator saves the role's default layout again.");
	}

	[Test]
	[Description("A role's defaults in the newer shape: the replaced column is named, and the primary column saved without a code ({name: Id, path: Id}) is in neither list.")]
	public void Analyze_ShouldNameTheRole_AndLeaveThePrimaryColumnOut() {
		// Act
		SavedListSettingsReport report = Analyze(new SavedPageSettingsRow("All employees", true, AllEmployeesBeforeTheFix));

		// Assert
		report.Replaced.Should().ContainSingle().Which.Should().BeEquivalentTo(
			new SavedListSettingsOwner("All employees", "role", "DataTable", ["PDS_UsrEquity"]));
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
		report.Broken.Should().ContainSingle().Which.Should().BeEquivalentTo(
			new SavedListSettingsOwner("Supervisor", "user", "DataTable", ["PDS_UsrOldPrice", "UsrBidText"]),
			options => options.WithStrictOrdering());
		report.Replaced.Should().BeNull();
		report.Note.Should().Be(string.Join(" ", SavedListSettingsAnalyzer.BrokenNote,
			SavedListSettingsAnalyzer.FixNote, SavedListSettingsAnalyzer.NobodyChangedNote));
		// The text the agent passes on, as the AI Accelerator PR session approved it on 21 Dec 2026.
		report.Note.Should().StartWith(
			"The people in broken set up this list their own way earlier (they sorted it, resized it or picked its "
			+ "columns), and their layout names a column the list can no longer show, so they see \"Column not found\" "
			+ "there.");
		report.Note.Should().EndWith("clio changed nobody's settings.");
	}

	[Test]
	[Description("An owner with two rows for the page (one per culture on the stand) is named once per list, with both rows' columns.")]
	public void Analyze_ShouldNameAnOwnerOnce_WhenItHasARowPerCulture() {
		// Act
		SavedListSettingsReport report = Analyze(
			new SavedPageSettingsRow("All employees", true, AllEmployeesBeforeTheFix),
			new SavedPageSettingsRow("All employees", true, SupervisorBeforeTheFix));

		// Assert
		report.Replaced.Should().ContainSingle().Which.Columns.Should().Equal("PDS_UsrEquity", "PDS_UsrBestBid");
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
			PageBefore(), PageAfter(), _ => null);

		// Assert
		report.Broken.Should().ContainSingle().Which.Columns.Should().Equal("UsrBidText");
	}

	[Test]
	[Description("Without the page as it was before the save, nothing is reported as replaced, and the note says the comparison was not made.")]
	public void Analyze_ShouldSaySoInTheNote_WhenThePageBeforeTheSaveIsUnknown() {
		// Act
		SavedListSettingsReport report = SavedListSettingsAnalyzer.Analyze(
			new SavedPageSettingsRead([new SavedPageSettingsRow("Supervisor", false, SupervisorBeforeTheFix)], null),
			null, PageAfter(), _ => TradeRequestColumns);

		// Assert
		report.Replaced.Should().BeNull();
		report.Broken.Should().BeNull();
		report.Note.Should().Be(string.Join(" ", SavedListSettingsAnalyzer.NotComparedNote,
			SavedListSettingsAnalyzer.NobodyChangedNote));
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
			null, null, _ => throw new AssertionException("nothing can be compared"));

		// Assert
		report.UncheckedOwners.Should().Equal("Supervisor", "All employees (role)");
		report.Broken.Should().BeNull();
		report.Replaced.Should().BeNull();
		report.Note.Should().Be(string.Format(SavedListSettingsAnalyzer.UncheckedNoteFormat,
			"SelectQuery failed: NotSupportedException"));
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
				 {"SysUserName":"","SysUserType":null,"ContactName":"Old user","ObjectData":null}]}
				""");

		// Act
		SavedPageSettingsRead read = new SavedPageSettingsReader(client, urls).Read("UsrTradeRequest_ListPage");

		// Assert
		read.ObjectDataFailure.Should().BeNull();
		read.Rows.Should().Equal(
			new SavedPageSettingsRow("Supervisor", false, "{}"),
			new SavedPageSettingsRow("All employees", true, "{}"),
			new SavedPageSettingsRow("Old user", false, null));
		string body = (string)client.ReceivedCalls().Single().GetArguments()[1];
		body.Should().Contain("\"SysProfileData\"").And.Contain("Schema__UsrTradeRequest_ListPage")
			.And.Contain("\"ObjectData\"");
	}

	[Test]
	[Description("A site that refuses ObjectData in a select still gets its owners named: the reader asks again without it and passes the refusal on.")]
	public void Read_ShouldAskAgainWithoutObjectData_WhenTheSiteRefusesIt() {
		// Arrange
		(IApplicationClient client, IServiceUrlBuilder urls) = Arrange();
		client.ExecutePostRequest(SelectUrl, Arg.Is<string>(body => body.Contains("\"ObjectData\"")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success":false,"errorInfo":{"message":"NotSupportedException"}}""");
		client.ExecutePostRequest(SelectUrl, Arg.Is<string>(body => !body.Contains("\"ObjectData\"")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""{"success":true,"rows":[{"SysUserName":"Supervisor","SysUserType":4}]}""");

		// Act
		SavedPageSettingsRead read = new SavedPageSettingsReader(client, urls).Read("UsrTradeRequest_ListPage");

		// Assert
		read.Rows.Should().Equal(new SavedPageSettingsRow("Supervisor", false, null));
		read.ObjectDataFailure.Should().Contain("NotSupportedException");
	}

	[Test]
	[Description("Nobody saved settings for the page: the probe stops after one select, before and after the save, and never reads the page.")]
	public void Probe_ShouldNotReadThePage_WhenNobodySavedSettings() {
		// Arrange
		Func<PageBundleInfo> noPageRead = () => throw new AssertionException("a page nobody saved settings for must not cost a get-page");

		// Act
		SavedListSettingsCheck check = SavedListSettingsProbe.Before(() => new SavedPageSettingsRead([], null), noPageRead);
		SavedListSettingsReport report = SavedListSettingsProbe.After(check, noPageRead, _ => null);

		// Assert
		report.Should().BeNull();
	}

	[Test]
	[Description("With saved settings, the probe reads the page before the save and again after it, and reports what the save replaced.")]
	public void Probe_ShouldCompareThePageBeforeAndAfterTheSave() {
		// Act
		SavedListSettingsCheck check = SavedListSettingsProbe.Before(
			() => new SavedPageSettingsRead([new SavedPageSettingsRow("Supervisor", false, SupervisorBeforeTheFix)], null),
			PageBefore);
		SavedListSettingsReport report = SavedListSettingsProbe.After(check, PageAfter, _ => TradeRequestColumns);

		// Assert
		report.Replaced.Should().ContainSingle().Which.Columns.Should().Equal("PDS_UsrBestBid");
	}

	[Test]
	[Description("A check that fails never fails the save: it comes back as a note naming why, with credentials redacted; a page that cannot be read before the save only drops the replaced comparison.")]
	public void Probe_ShouldReturnANote_WhenTheCheckFails() {
		// Arrange
		SavedPageSettingsRead supervisor =
			new([new SavedPageSettingsRow("Supervisor", false, SupervisorBeforeTheFix)], null);

		// Act
		SavedListSettingsReport failedRead = SavedListSettingsProbe.After(
			SavedListSettingsProbe.Before(() => throw new InvalidOperationException("401 for http://u:secret@sandbox"),
				PageBefore),
			PageAfter, _ => TradeRequestColumns);
		SavedListSettingsReport unreadAfter = SavedListSettingsProbe.After(
			SavedListSettingsProbe.Before(() => supervisor, PageBefore), () => null, _ => TradeRequestColumns);
		SavedListSettingsReport unreadBefore = SavedListSettingsProbe.After(
			SavedListSettingsProbe.Before(() => supervisor, () => throw new InvalidOperationException("timeout")),
			PageAfter, _ => TradeRequestColumns);

		// Assert
		failedRead.Broken.Should().BeNull();
		failedRead.Note.Should().StartWith(SavedListSettingsProbe.FailureNotePrefix).And.NotContain("secret");
		unreadAfter.Note.Should().Be(SavedListSettingsProbe.FailureNotePrefix
			+ "the page could not be read back after the save.");
		unreadBefore.Replaced.Should().BeNull();
		unreadBefore.Note.Should().StartWith(SavedListSettingsAnalyzer.NotComparedNote);
	}

	private static (IApplicationClient, IServiceUrlBuilder) Arrange() {
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urls = Substitute.For<IServiceUrlBuilder>();
		urls.Build(ServiceUrlBuilder.KnownRoute.Select).Returns(SelectUrl);
		return (client, urls);
	}
}
