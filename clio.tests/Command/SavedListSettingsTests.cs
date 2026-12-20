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
/// APD-21135: who sees "Column not found" after a list column change. The saved-settings shapes are the ones read from
/// <c>SysProfileData</c> on a local Creatio on 20 Dec 2026; the page shape is get-page's merged bundle of
/// <c>Contacts_ListPage</c> on the same stand, cut down to one list.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class SavedListSettingsTests {

	private const string SelectUrl = "http://sandbox/0/DataService/json/SyncReply/SelectQuery";

	// The D&M rehearsal: the money columns were text filled by page code (PB-44), then replaced again (PB-47).
	private static readonly IReadOnlySet<string> TradeBidColumns =
		new HashSet<string>(StringComparer.Ordinal) { "Id", "Name", "UsrBestBid", "UsrEquity", "Owner" };

	private static PageBundleInfo Page() => new() {
		ViewConfig = JsonNode.Parse("""
			[{"type":"crt.GridContainer","columns":["minmax(32px, 1fr)"],"items":[
			  {"type":"crt.DataGrid","name":"DataTable","items":"$Items","columns":[
			    {"id":"1","code":"PDS_Name","caption":"Name"},
			    {"id":"2","code":"PDS_UsrBestBid","path":"UsrBestBid"},
			    {"id":"3","code":"PDS_UsrEquity","path":"UsrEquity"}]}],
			  "name":"MainContainer"}]
			""")!.AsArray(),
		ViewModelConfig = JsonNode.Parse("""
			{"attributes":{"Items":{"isCollection":true,"modelConfig":{"path":"PDS",
			  "sortingConfig":{"attributeName":"ItemsSorting"}},
			  "viewModelConfig":{"attributes":{"PDS_Name":{"modelConfig":{"path":"PDS.Name"}},
			    "PDS_UsrBestBid":{"modelConfig":{"path":"PDS.UsrBestBid"}}}}}}}
			""")!.AsObject(),
		ModelConfig = JsonNode.Parse("""
			{"dataSources":{"PDS":{"type":"crt.EntityDataSource","config":{"entitySchemaName":"UsrTradeRequest"}}}}
			""")!.AsObject()
	};

	// The older shape (Cases_ListPage on the stand): columns with code and path, sorting in the view model.
	private const string StaleUserSettings = """
		{"name":"","schema":{"viewConfigDiff":[{"operation":"merge","name":"DataTable","values":{"columns":[
		  {"id":"1","code":"PDS_Name","path":"Name","width":200},
		  {"id":"9","code":"PDS_BestBidText","caption":"Best bid","width":120},
		  {"id":"8","code":"PDS_Owner","path":"Owner","width":150}]}}],
		 "viewModelConfig":{"attributes":{"ItemsSorting":{"value":[{"direction":"desc","columnName":"BestBidText"}]}}},
		 "modelConfig":{}}}
		""";

	// The newer shape (TechnicalUsers_ListPage on the stand): _designOptions.designSettings.
	private const string StaleRoleSettings = """
		{"name":"A29A3BA5-4B0D-DE11-9A51-005056C00008","schema":{"viewConfigDiff":[{"operation":"merge","name":"DataTable",
		 "values":{"_designOptions":{"designSettings":{"sorting":[{"direction":"asc","columnName":"UsrEquityText"}],
		  "columns":[
		   {"viewMetadata":{"id":"1","code":"PDS_Name"},"modelMetadata":{"type":"default","path":"Name","name":"Name"}},
		   {"viewMetadata":{"id":"7","code":"PDS_EquityText"},"modelMetadata":{"type":"default","name":"EquityText"}}]}}}}],
		 "viewModelConfig":{},"modelConfig":{}}}
		""";

	private const string CurrentSettings = """
		{"name":"","schema":{"viewConfigDiff":[{"operation":"merge","name":"DataTable","values":{"columns":[
		  {"id":"2","code":"PDS_UsrBestBid","path":"UsrBestBid","width":140}]}}],"viewModelConfig":{},"modelConfig":{}}}
		""";

	private static SavedListSettingsReport Analyze(params SavedPageSettingsRow[] rows) =>
		SavedListSettingsAnalyzer.Analyze(new SavedPageSettingsRead(rows, null), Page(), _ => TradeBidColumns);

	[Test]
	[Description("The rehearsal's case: a user's saved columns and sorting name the page-code text column that was replaced, so that user is named with those columns; a column the user added from the object is not.")]
	public void Analyze_ShouldNameTheUser_WhoseSavedColumnsTheListNoLongerHas() {
		// Act
		SavedListSettingsReport report = Analyze(new SavedPageSettingsRow("Supervisor", false, StaleUserSettings));

		// Assert
		report.Should().NotBeNull();
		report.Affected.Should().ContainSingle().Which.Should().BeEquivalentTo(new SavedListSettingsOwner(
			"Supervisor", "user", "DataTable", ["PDS_BestBidText", "BestBidText"]),
			options => options.WithStrictOrdering(),
			because: "the replaced column and the sorting on it are what make the list say 'Column not found', "
				+ "while Owner is a column of the object the browser can add back from its path");
		report.Note.Should().Be(SavedListSettingsAnalyzer.AffectedNote);
	}

	[Test]
	[Description("Defaults an administrator saved for a role, in the newer designSettings shape, are reported as the role's.")]
	public void Analyze_ShouldNameTheRole_WhenItsDefaultsNameAColumnTheListNoLongerHas() {
		// Act
		SavedListSettingsReport report = Analyze(new SavedPageSettingsRow("All employees", true, StaleRoleSettings));

		// Assert
		report.Affected.Should().ContainSingle().Which.Should().BeEquivalentTo(new SavedListSettingsOwner(
			"All employees", "role", "DataTable", ["PDS_EquityText", "UsrEquityText"]));
	}

	[Test]
	[Description("An owner with two rows for the page (one per culture on the stand) is named once per list, with both rows' columns.")]
	public void Analyze_ShouldNameAnOwnerOnce_WhenItHasARowPerCulture() {
		// Act
		SavedListSettingsReport report = Analyze(
			new SavedPageSettingsRow("All employees", true, StaleRoleSettings),
			new SavedPageSettingsRow("All employees", true, StaleUserSettings));

		// Assert
		report.Affected.Should().ContainSingle().Which.Columns.Should().Equal(
			"PDS_EquityText", "UsrEquityText", "PDS_BestBidText", "BestBidText");
	}

	[Test]
	[Description("Settings that name only columns the list or its object has affect nobody, so the write's answer carries no field.")]
	public void Analyze_ShouldReportNothing_WhenEverySavedColumnStillResolves() {
		// Act
		SavedListSettingsReport report = Analyze(
			new SavedPageSettingsRow("Supervisor", false, CurrentSettings),
			new SavedPageSettingsRow("Broken", false, "not json"),
			new SavedPageSettingsRow("Empty", false, null));

		// Assert
		report.Should().BeNull(because: "a report that names nobody would be noise on every page write");
	}

	[Test]
	[Description("Saved settings of a list that is gone from the page are never shown, so they break nothing.")]
	public void Analyze_ShouldIgnoreSettings_OfAListThePageNoLongerHas() {
		// Arrange
		string otherList = StaleUserSettings.Replace("\"name\":\"DataTable\"", "\"name\":\"OldBidsList\"")
			.Replace("\"ItemsSorting\"", "\"OldBidsSorting\"");

		// Act
		SavedListSettingsReport report = Analyze(new SavedPageSettingsRow("Supervisor", false, otherList));

		// Assert
		report.Should().BeNull();
	}

	[Test]
	[Description("With the object's columns unknown, only columns with no path are judged, so a guess never reports a working column as broken.")]
	public void Analyze_ShouldJudgeOnlyPathlessColumns_WhenTheObjectsColumnsAreUnknown() {
		// Act
		SavedListSettingsReport report = SavedListSettingsAnalyzer.Analyze(
			new SavedPageSettingsRead([new SavedPageSettingsRow("Supervisor", false, StaleUserSettings)], null),
			Page(), _ => null);

		// Assert
		report.Affected.Should().ContainSingle().Which.Columns.Should().Equal("PDS_BestBidText");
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
			Page(), _ => throw new AssertionException("the page is not needed when nothing can be compared"));

		// Assert
		report.Affected.Should().BeNull();
		report.UncheckedOwners.Should().Equal("Supervisor", "All employees (role)");
		report.Note.Should().Contain("NotSupportedException").And.Contain("Restore default settings");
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
	[Description("Nobody saved settings for the page: the probe stops after one select and never reads the page back.")]
	public void Probe_ShouldNotReadThePage_WhenNobodySavedSettings() {
		// Act
		SavedListSettingsReport report = SavedListSettingsProbe.TryReport(
			() => new SavedPageSettingsRead([], null),
			() => throw new AssertionException("a page nobody saved settings for must not cost a get-page"),
			_ => null);

		// Assert
		report.Should().BeNull();
	}

	[Test]
	[Description("A check that fails never fails the save: it comes back as a note naming why, with credentials redacted.")]
	public void Probe_ShouldReturnANote_WhenTheCheckFails() {
		// Act
		SavedListSettingsReport report = SavedListSettingsProbe.TryReport(
			() => throw new InvalidOperationException("401 for http://u:secret@sandbox"),
			() => Page(),
			_ => TradeBidColumns);
		SavedListSettingsReport unread = SavedListSettingsProbe.TryReport(
			() => new SavedPageSettingsRead([new SavedPageSettingsRow("Supervisor", false, StaleUserSettings)], null),
			() => null,
			_ => TradeBidColumns);

		// Assert
		report.Affected.Should().BeNull();
		report.Note.Should().StartWith(SavedListSettingsProbe.FailureNotePrefix).And.NotContain("secret");
		unread.Note.Should().Be(SavedListSettingsProbe.FailureNotePrefix
			+ "the page could not be read back after the save.");
	}

	private static (IApplicationClient, IServiceUrlBuilder) Arrange() {
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urls = Substitute.For<IServiceUrlBuilder>();
		urls.Build(ServiceUrlBuilder.KnownRoute.Select).Returns(SelectUrl);
		return (client, urls);
	}
}
