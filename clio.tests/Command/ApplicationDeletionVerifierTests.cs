using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using ATF.Repository.Mock;
using Clio.Command;
using Clio.Command.PackageCommand;
using Clio.Common;
using Clio.Common.EntitySchema;
using Clio.Package;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>
/// Covers the snapshot before <c>delete-app</c> uninstalls an application and the read-back after it: rows still
/// present are leftovers, tables and package folders are warnings, and a read that fails is "could not verify".
/// </summary>
[TestFixture]
[Category("Unit")]
public sealed class ApplicationDeletionVerifierTests {

	private const string SelectUrl = "http://sandbox/0/DataService/json/SyncReply/SelectQuery";
	private const string AppId = "4c3f3a3c-1d2e-4f50-8a6b-7c8d9e0f1a2b";
	private const string OtherAppId = "9a9a9a9a-1d2e-4f50-8a6b-7c8d9e0f1a2b";
	private const string AppCode = "UsrHrDocument";
	private const string PackageName = "UsrHrDocument";
	private const string EntityId = "11111111-2222-3333-4444-555555555555";
	private const string ReplacementId = "66666666-2222-3333-4444-555555555555";
	private const string EntityName = "UsrHrDocumentType";
	private const string ReplacementName = "Contact";
	private const string PageId = "77777777-2222-3333-4444-555555555555";
	private const string PageName = "UsrHrDocument_FormPage";
	private const string EntityManager = "EntitySchemaManager";
	private const string PageManager = "ClientUnitSchemaManager";

	private IApplicationClient _client = null!;
	private IAppTargetPackageResolver _packageResolver = null!;
	private IClioGateway _clioGateway = null!;
	private ISqlScriptExecutor _sqlScriptExecutor = null!;
	private INavigationCacheResetter _cacheResetter = null!;
	private IFileDesignModeStateReader _fileDesignMode = null!;
	private IEnvironmentPackageFolderResolver _folderResolver = null!;
	private EnvironmentSettings _settings = null!;
	private DataProviderMock _dataProvider = null!;
	private IRuntimeEntitySchemaReader _runtimeSchemaReader = null!;
	private List<Dictionary<string, object>> _installedApps = null!;
	private List<Dictionary<string, object>> _schemaRows = null!;
	private readonly List<JsonElement> _schemaQueries = [];
	private readonly List<JsonElement> _readBackSchemaQueries = [];
	private readonly List<JsonElement> _requests = [];
	private HashSet<string>? _leftoverSchemaIds;
	private bool _uninstalled;
	private readonly Dictionary<string, Func<string>> _before = new(StringComparer.Ordinal);
	private readonly Dictionary<string, Func<string>> _after = new(StringComparer.Ordinal);

	[SetUp]
	public void SetUp() {
		_uninstalled = false;
		_before.Clear();
		_after.Clear();
		_before["SysInstalledApp"] = () => Answer(new { Id = AppId, Name = "HR documents", Code = AppCode });
		_before["SysPackageInInstalledApp"] = () => Answer(new { AppId, PackageName });
		_schemaQueries.Clear();
		_readBackSchemaQueries.Clear();
		_requests.Clear();
		_leftoverSchemaIds = null;
		_schemaRows = [
			SchemaRow(EntityId, EntityName, EntityManager, extendParent: false),
			SchemaRow(ReplacementId, ReplacementName, EntityManager, extendParent: true),
			SchemaRow(PageId, PageName, PageManager, extendParent: false)
		];
		_installedApps = [AppRow(AppId, "HR documents", AppCode)];
		_after["SysInstalledApp"] = () => Answer();
		_after["SysPackage"] = () => Answer();
		_after["SysSchema"] = () => Answer();

		_client = Substitute.For<IApplicationClient>();
		_client.ExecutePostRequest(SelectUrl, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(call => Route(call.ArgAt<string>(1)));
		IServiceUrlBuilder urls = Substitute.For<IServiceUrlBuilder>();
		urls.Build(ServiceUrlBuilder.KnownRoute.Select).Returns(SelectUrl);
		_packageResolver = Substitute.For<IAppTargetPackageResolver>();
		_packageResolver.ReadApplicationPackages(_client, urls, AppId)
			.Returns([new AppPackageReference("pkg-uid", PackageName)]);
		_clioGateway = Substitute.For<IClioGateway>();
		_sqlScriptExecutor = Substitute.For<ISqlScriptExecutor>();
		_cacheResetter = Substitute.For<INavigationCacheResetter>();
		_cacheResetter.TryReset(Arg.Any<IApplicationClient>(), Arg.Any<EnvironmentSettings>()).Returns((string?)null);
		_fileDesignMode = Substitute.For<IFileDesignModeStateReader>();
		_fileDesignMode.GetIsFileDesignModeEnabled().Returns(false);
		_folderResolver = Substitute.For<IEnvironmentPackageFolderResolver>();
		_settings = new EnvironmentSettings { Uri = "http://sandbox" };
		_dataProvider = new DataProviderMock();
		_dataProvider.MockItems("SysInstalledApp").Returns(_installedApps);
		_runtimeSchemaReader = Substitute.For<IRuntimeEntitySchemaReader>();
		_runtimeSchemaReader.GetByName(Arg.Any<string>()).Returns(call => RuntimeSchema(call.ArgAt<string>(0)));
		Verifier = new ApplicationDeletionVerifier(_client, urls, _settings, _packageResolver, _clioGateway,
			_sqlScriptExecutor, _cacheResetter, _fileDesignMode, _folderResolver, _dataProvider, _runtimeSchemaReader,
			Substitute.For<ILogger>());
	}

	private static Dictionary<string, object> AppRow(string id, string name, string code) => new() {
		["Id"] = Guid.Parse(id), ["Name"] = name, ["Code"] = code
	};

	private static Dictionary<string, object> SchemaRow(string id, string name, string manager, bool extendParent) => new() {
		["Id"] = id, ["Name"] = name, ["ManagerName"] = manager, ["ExtendParent"] = extendParent
	};

	private static RuntimeEntitySchemaResult RuntimeSchema(string name, bool isDbView = false, bool isVirtual = false) =>
		new(Guid.NewGuid(), name, Guid.NewGuid(), null, null, [], IsDBView: isDbView, IsVirtual: isVirtual);

	/// <summary>
	/// Answers a SysSchema Select as the server would: it applies a ManagerName filter and the page window, so a
	/// manager filter or a missing page shows in what the verifier records.
	/// </summary>
	private string AnswerSchemaQuery(JsonElement query) {
		_schemaQueries.Add(query.Clone());
		IEnumerable<Dictionary<string, object>> rows = FilterValues(query, "SysPackage.Name").SequenceEqual([PackageName])
			? _schemaRows
			: [];
		if (query.TryGetProperty("filters", out JsonElement filters)
			&& filters.TryGetProperty("items", out JsonElement items)) {
			foreach (JsonProperty item in items.EnumerateObject()) {
				if (item.Value.TryGetProperty("leftExpression", out JsonElement left)
					&& left.GetProperty("columnPath").GetString() == "ManagerName") {
					string manager = item.Value.GetProperty("rightExpression").GetProperty("parameter")
						.GetProperty("value").GetString()!;
					rows = rows.Where(row => (string)row["ManagerName"] == manager);
				}
			}
		}
		int offset = query.TryGetProperty("rowsOffset", out JsonElement o) ? o.GetInt32() : -1;
		int count = query.GetProperty("rowCount").GetInt32();
		rows = rows.Skip(Math.Max(offset, 0)).Take(count);
		return "{\"success\":true,\"rows\":" + JsonSerializer.Serialize(rows) + "}";
	}

	private ApplicationDeletionVerifier Verifier { get; set; } = null!;

	private string Route(string body) {
		using JsonDocument document = JsonDocument.Parse(body);
		string root = document.RootElement.GetProperty("rootSchemaName").GetString() ?? string.Empty;
		_requests.Add(document.RootElement.Clone());
		if (!FilterMatches(root, document.RootElement)) {
			return Answer();
		}
		if (!_uninstalled && root == "SysSchema") {
			return AnswerSchemaQuery(document.RootElement);
		}
		if (_uninstalled && root == "SysSchema") {
			_readBackSchemaQueries.Add(document.RootElement.Clone());
			if (_leftoverSchemaIds is not null) {
				return Answer(FilterIds(document.RootElement)
					.Where(_leftoverSchemaIds.Contains)
					.Select(id => (object)new { Id = id, Name = "Usr" + id[..8] })
					.ToArray());
			}
		}
		Dictionary<string, Func<string>> answers = _uninstalled ? _after : _before;
		return answers.TryGetValue(root, out Func<string>? answer) ? answer() : Answer();
	}

	/// <summary>
	/// Whether a query asks for the recorded rows the way the verifier must: the package links and the package
	/// read-back by package name, the app read-back by the app's Id. A query on the wrong column or value gets
	/// no rows, so it cannot pass by accident.
	/// </summary>
	private bool FilterMatches(string root, JsonElement query) => (root, _uninstalled) switch {
		("SysPackageInInstalledApp", false) => FilterValues(query, "SysPackage.Name").Contains(PackageName),
		("SysInstalledApp", true) => FilterValues(query, "Id").SequenceEqual([AppId]),
		("SysPackage", true) => FilterValues(query, "Name").Contains(PackageName),
		_ => true
	};

	/// <summary>The values a query compares <paramref name="column"/> with, from a comparison or an IN filter.</summary>
	private static IReadOnlyList<string> FilterValues(JsonElement query, string column) {
		List<string> values = [];
		if (!query.TryGetProperty("filters", out JsonElement filters)
			|| !filters.TryGetProperty("items", out JsonElement items)) {
			return values;
		}
		foreach (JsonProperty item in items.EnumerateObject()) {
			if (item.Value.GetProperty("leftExpression").GetProperty("columnPath").GetString() != column) {
				continue;
			}
			if (item.Value.TryGetProperty("rightExpression", out JsonElement right)) {
				values.Add(right.GetProperty("parameter").GetProperty("value").GetString()!);
			}
			if (item.Value.TryGetProperty("rightExpressions", out JsonElement rights)) {
				values.AddRange(rights.EnumerateArray()
					.Select(expression => expression.GetProperty("parameter").GetProperty("value").GetString()!));
			}
		}
		return values;
	}

	private static IReadOnlyList<string> Columns(JsonElement query) => query.GetProperty("columns")
		.GetProperty("items").EnumerateObject()
		.Select(column => column.Value.GetProperty("expression").GetProperty("columnPath").GetString()!)
		.ToList();

	/// <summary>The Ids a read-back query's IN filter carries.</summary>
	private static IReadOnlyList<string> FilterIds(JsonElement query) => query.GetProperty("filters")
		.GetProperty("items").GetProperty("filter0").GetProperty("rightExpressions").EnumerateArray()
		.Select(expression => expression.GetProperty("parameter").GetProperty("value").GetString()!)
		.ToList();

	private static List<Dictionary<string, object>> ManySchemaRows(int count) => Enumerable.Range(0, count)
		.Select(index => SchemaRow(Guid.NewGuid().ToString(), $"UsrSchema{index}", PageManager, extendParent: false))
		.ToList();

	private static string Answer(params object[] rows) =>
		"""{"success":true,"rows":""" + JsonSerializer.Serialize(rows) + "}";

	private ApplicationDeletionReadBack SnapshotUninstallReadBack() {
		ApplicationDeletionSnapshot snapshot = Verifier.Snapshot(AppCode);
		_uninstalled = true;
		return Verifier.ReadBack(snapshot);
	}

	private ApplicationDeletionReadBack SnapshotUninstallReadBackReset() =>
		Verifier.ResetConfigurationCache(SnapshotUninstallReadBack());

	[Test]
	[Description("The snapshot resolves the app by code case-insensitively and records its own packages and entity schema rows.")]
	public void Snapshot_Should_Record_Packages_And_Entity_Schemas() {
		// Act
		ApplicationDeletionSnapshot snapshot = Verifier.Snapshot("usrhrdocument");

		// Assert
		snapshot.AppId.Should().Be(AppId);
		snapshot.Packages.Should().Equal(PackageName);
		snapshot.Schemas.Select(schema => (schema.Name, schema.OwnsTable)).Should()
			.BeEquivalentTo([(EntityName, true), (ReplacementName, false), (PageName, false)],
				because: "every SysSchema row of the package is read back; only a new stored entity owns a table");
	}

	[Test]
	[Description("A package another installed application also links is kept by the uninstall, so it is not read back.")]
	public void Snapshot_Should_Skip_A_Package_Shared_With_Another_App() {
		// Arrange
		_before["SysPackageInInstalledApp"] = () => Answer(new { AppId, PackageName },
			new { AppId = OtherAppId, PackageName });

		// Act
		ApplicationDeletionSnapshot snapshot = Verifier.Snapshot(AppCode);

		// Assert
		snapshot.Packages.Should().BeEmpty(because: "the other application keeps the shared package installed");
	}

	[Test]
	[Description("An app that is not installed fails the snapshot, as uninstall-app-remote's own lookup does.")]
	public void Snapshot_Should_Throw_When_The_App_Is_Not_Installed() {
		// Act
		Action act = () => Verifier.Snapshot("UsrMissing");

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*UsrMissing*not found*");
	}

	[Test]
	[Description("A SysPackage row still present after the uninstall is a leftover naming the package.")]
	public void ReadBack_Should_Report_A_Leftover_SysPackage_Row() {
		// Arrange
		_after["SysPackage"] = () => Answer(new { Name = PackageName });

		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBack();

		// Assert
		readBack.Leftovers.Should().ContainSingle()
			.Which.Should().Be(new ApplicationDeletionLeftover("SysPackage", PackageName));
		readBack.DescribeLeftovers().Should().Contain("SysPackage 'UsrHrDocument'");
	}

	[Test]
	[Description("Leftover SysInstalledApp and SysSchema rows are leftovers too, the schema named once.")]
	public void ReadBack_Should_Report_Leftover_App_And_Schema_Rows() {
		// Arrange
		_after["SysInstalledApp"] = () => Answer(new { Id = AppId });
		_after["SysSchema"] = () => Answer(new { Id = EntityId, Name = EntityName });

		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBack();

		// Assert
		readBack.Leftovers.Should().BeEquivalentTo([
			new ApplicationDeletionLeftover("SysInstalledApp", AppCode),
			new ApplicationDeletionLeftover("SysSchema", EntityName)
		]);
	}

	[Test]
	[Description("A clean read-back reports no leftover, and only the separate reset phase resets the configuration cache.")]
	public void ReadBack_Should_Report_No_Leftover_When_Every_Row_Is_Gone() {
		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBack();

		// Assert
		readBack.Leftovers.Should().BeEmpty();
		readBack.DescribeLeftovers().Should().BeNull();
		readBack.PackageRowsGone.Should().BeTrue();
		_cacheResetter.DidNotReceiveWithAnyArgs().TryReset(default!, default!);
	}

	[Test]
	[Description("The reset phase resets the configuration cache once and notes it in the result.")]
	public void ResetConfigurationCache_Should_Reset_Once_And_Note_It() {
		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBackReset();

		// Assert
		readBack.CacheReset.Should().BeTrue();
		_cacheResetter.Received(1).TryReset(_client, _settings);
	}

	[Test]
	[Description("With cliogate, a surviving entity table is a warning naming it and its row count; a replacement's table is not checked.")]
	public void ReadBack_Should_Warn_About_A_Surviving_Table_Counted_Through_Sql() {
		// Arrange
		_clioGateway.IsCompatibleWith(ApplicationDeletionVerifier.SqlClioGateVersion).Returns(true);
		_sqlScriptExecutor.Execute(Arg.Is<string>(sql => sql.Contains($"\"{EntityName}\"")), _client, _settings)
			.Returns("""[{"RowCount":3}]""");

		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBack();

		// Assert
		readBack.Leftovers.Should().BeEmpty(because: "a surviving table is a warning, not a failure");
		readBack.Warnings.Should().ContainSingle(warning => warning.Contains("Table UsrHrDocumentType survived")
			&& warning.Contains("3 row(s)"));
		_sqlScriptExecutor.DidNotReceive().Execute(Arg.Is<string>(sql => sql.Contains(ReplacementName)),
			Arg.Any<IApplicationClient>(), Arg.Any<EnvironmentSettings>());
	}

	[Test]
	[Description("With cliogate, a table the database says does not exist draws no warning.")]
	public void ReadBack_Should_Not_Warn_When_Sql_Finds_No_Table() {
		// Arrange
		_clioGateway.IsCompatibleWith(ApplicationDeletionVerifier.SqlClioGateVersion).Returns(true);
		_sqlScriptExecutor.Execute(Arg.Any<string>(), _client, _settings)
			.Returns("ExecuteSQL ERROR: Invalid object name 'UsrHrDocumentType'.");

		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBack();

		// Assert
		readBack.Warnings.Should().BeEmpty();
	}

	[Test]
	[Description("Without cliogate, the warning names the entity tables that may survive and that a same-name entity takes their rows over.")]
	public void ReadBack_Should_Name_Tables_That_May_Survive_Without_Sql() {
		// Arrange
		_clioGateway.IsCompatibleWith(Arg.Any<string>()).Returns(false);

		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBack();

		// Assert
		readBack.Warnings.Should().ContainSingle(warning => warning.Contains("may survive")
			&& warning.Contains(EntityName) && !warning.Contains(ReplacementName)
			&& warning.Contains("same-name entity"));
		_sqlScriptExecutor.DidNotReceiveWithAnyArgs().Execute(default!, default!, default!);
	}

	[Test]
	[Description("In file system mode, a local Pkg/<package> folder that is still on disk is a warning naming it; nothing is deleted.")]
	public void ReadBack_Should_Warn_About_A_Local_Package_Folder_In_File_System_Mode() {
		// Arrange
		_settings.EnvironmentPath = "/srv/creatio";
		_fileDesignMode.GetIsFileDesignModeEnabled().Returns(true);
		_folderResolver.Resolve(null, PackageName, "/srv/creatio")
			.Returns(EnvironmentPackageFolderResolution.Found("/srv/creatio/Terrasoft.Configuration/Pkg/UsrHrDocument"));

		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBack();

		// Assert
		readBack.Warnings.Should().Contain(warning =>
			warning.Contains("/srv/creatio/Terrasoft.Configuration/Pkg/UsrHrDocument")
			&& warning.Contains("file system mode"));
		readBack.Leftovers.Should().BeEmpty();
	}

	[Test]
	[Description("In file system mode without a registered local site folder, the warning says the package folder may survive on the server.")]
	public void ReadBack_Should_Warn_Folder_May_Survive_On_The_Server_Without_A_Local_Path() {
		// Arrange
		_fileDesignMode.GetIsFileDesignModeEnabled().Returns(true);

		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBack();

		// Assert
		readBack.Warnings.Should().Contain(warning => warning.Contains("Pkg/UsrHrDocument")
			&& warning.Contains("may survive on the server"));
		_folderResolver.DidNotReceiveWithAnyArgs().Resolve(default!, default!, default);
	}

	[Test]
	[Description("With file system mode off, no package folder is looked for or reported.")]
	public void ReadBack_Should_Not_Look_For_Folders_When_File_System_Mode_Is_Off() {
		// Arrange
		_settings.EnvironmentPath = "/srv/creatio";

		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBack();

		// Assert
		readBack.Warnings.Should().NotContain(warning => warning.Contains("Pkg/"));
		_folderResolver.DidNotReceiveWithAnyArgs().Resolve(default!, default!, default);
	}

	[Test]
	[Description("A read-back the site cannot answer is a 'could not verify' warning, not a leftover.")]
	public void ReadBack_Should_Warn_When_The_Read_Back_Cannot_Read_The_Site() {
		// Arrange
		_after["SysPackage"] = () => """{"success":false,"errorInfo":{"message":"Access denied"}}""";

		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBack();

		// Assert
		readBack.Leftovers.Should().BeEmpty(because: "an unreadable site proves nothing was left");
		readBack.Warnings.Should().Contain(warning => warning.Contains("Could not verify that the SysPackage rows are gone"));
	}

	[Test]
	[Description("No SysPackage row in the database while the cache reset fails: a stale-cache warning quoting the server, and no leftover.")]
	public void ReadBack_Should_Warn_The_Cache_Is_Stale_When_The_Database_Is_Clean_But_The_Reset_Fails() {
		// Arrange
		_cacheResetter.TryReset(_client, _settings).Returns(NavigationCacheResetter.WarningPrefix
			+ "SysPackage contains packages with duplicate names: 'UsrHrDocument'");

		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBackReset();

		// Assert
		readBack.Leftovers.Should().BeEmpty();
		readBack.CacheReset.Should().BeFalse();
		readBack.Warnings.Should().Contain(warning => warning.Contains("configuration cache is stale")
			&& warning.Contains("no leftover package rows")
			&& warning.Contains("SysPackage contains packages with duplicate names: 'UsrHrDocument'")
			&& !warning.StartsWith(NavigationCacheResetter.WarningPrefix, StringComparison.Ordinal));
	}

	[Test]
	[Description("A SysPackage row left in the database while the cache reset fails: the row is the leftover, the reset text stays a plain warning.")]
	public void ReadBack_Should_Report_The_Row_And_Keep_The_Reset_Text_When_Both_Fail() {
		// Arrange
		_after["SysPackage"] = () => Answer(new { Name = PackageName });
		string resetFailure = NavigationCacheResetter.WarningPrefix
			+ "SysPackage contains packages with duplicate names: 'UsrHrDocument'";
		_cacheResetter.TryReset(_client, _settings).Returns(resetFailure);

		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBackReset();

		// Assert
		readBack.Leftovers.Should().ContainSingle().Which.Name.Should().Be(PackageName);
		readBack.Warnings.Should().Contain(resetFailure);
		readBack.Warnings.Should().NotContain(warning => warning.Contains("configuration cache is stale"));
	}

	[Test]
	[Description("Two SysPackage rows of one recorded name are one leftover that says how many rows are left.")]
	public void ReadBack_Should_Count_Duplicate_SysPackage_Rows() {
		// Arrange
		_after["SysPackage"] = () => Answer(new { Name = PackageName }, new { Name = PackageName });

		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBack();

		// Assert
		readBack.Leftovers.Should().ContainSingle().Which.Name.Should().Be("UsrHrDocument (2 rows)");
	}

	[Test]
	[Description("A cliogate detection that throws counts as no SQL: the tables are named as ones that may survive.")]
	public void ReadBack_Should_Fall_Back_To_The_Named_Warning_When_Cliogate_Detection_Throws() {
		// Arrange
		_clioGateway.IsCompatibleWith(Arg.Any<string>()).Throws(new InvalidOperationException("boom"));

		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBack();

		// Assert
		readBack.Warnings.Should().ContainSingle(warning => warning.Contains("may survive") && warning.Contains(EntityName));
	}

	[Test]
	[Description("A client-unit page row (ClientUnitSchemaManager) left after the uninstall is a SysSchema leftover naming the page.")]
	public void ReadBack_Should_Report_A_Leftover_Page_Schema_Row() {
		// Arrange
		_after["SysSchema"] = () => Answer(new { Id = PageId, Name = PageName });

		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBack();

		// Assert
		readBack.Leftovers.Should().ContainSingle()
			.Which.Should().Be(new ApplicationDeletionLeftover("SysSchema", PageName));
		readBack.DescribeLeftovers().Should().Contain($"SysSchema '{PageName}'");
	}

	[Test]
	[Description("The schema read pages through every SysSchema row of a package instead of stopping at one page.")]
	public void Snapshot_Should_Page_Through_Every_Schema_Row() {
		// Arrange
		int total = ApplicationDeletionVerifier.SchemaPageSize + 1;
		_schemaRows = Enumerable.Range(0, total)
			.Select(index => SchemaRow(Guid.NewGuid().ToString(), $"UsrSchema{index}", PageManager, extendParent: false))
			.ToList();

		// Act
		ApplicationDeletionSnapshot snapshot = Verifier.Snapshot(AppCode);

		// Assert
		snapshot.Schemas.Should().HaveCount(total, because: "a row past the first page would otherwise go unchecked");
		snapshot.Warnings.Should().BeEmpty();
		_schemaQueries.Select(query => query.GetProperty("rowsOffset").GetInt32()).Should()
			.Equal(0, ApplicationDeletionVerifier.SchemaPageSize);
	}

	[TestCase(true, false)]
	[TestCase(false, true)]
	[Description("A database-view or virtual entity owns no table, so it is not reported as a surviving table.")]
	public void ReadBack_Should_Not_Report_A_View_Or_Virtual_Entity_As_A_Table(bool isDbView, bool isVirtual) {
		// Arrange
		_runtimeSchemaReader.GetByName(EntityName).Returns(RuntimeSchema(EntityName, isDbView, isVirtual));
		_clioGateway.IsCompatibleWith(Arg.Any<string>()).Returns(false);

		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBack();

		// Assert
		readBack.Warnings.Should().NotContain(warning => warning.Contains(EntityName));
	}

	[Test]
	[Description("The snapshot finds the app in the same source uninstall-app-remote reads (the data provider), not a separate Select.")]
	public void Snapshot_Should_Resolve_The_App_From_The_Commands_Source() {
		// Arrange
		_before["SysInstalledApp"] = () => Answer();

		// Act
		ApplicationDeletionSnapshot snapshot = Verifier.Snapshot(AppCode);

		// Assert
		snapshot.AppId.Should().Be(AppId);
	}

	[Test]
	[Description("When one app's Name equals another app's Code, the snapshot refuses as ambiguous instead of recording either.")]
	public void Snapshot_Should_Refuse_When_The_Name_Matches_Several_Apps() {
		// Arrange
		_installedApps.Add(AppRow(OtherAppId, AppCode, "UsrOther"));
		_before["SysInstalledApp"] = () => Answer(new { Id = AppId, Name = "HR documents", Code = AppCode },
			new { Id = OtherAppId, Name = AppCode, Code = "UsrOther" });

		// Act
		Action act = () => Verifier.Snapshot(AppCode);

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*ambiguous*UsrOther*");
	}

	[Test]
	[Description("When the SysPackage read-back failed, a failed cache reset is a plain warning: nothing checked that the database holds no leftover package row.")]
	public void ResetConfigurationCache_Should_Not_Claim_A_Clean_Database_When_The_Package_Read_Failed() {
		// Arrange
		_after["SysPackage"] = () => """{"success":false,"errorInfo":{"message":"Access denied"}}""";
		string resetFailure = NavigationCacheResetter.WarningPrefix + "SysPackage contains packages with duplicate names";
		_cacheResetter.TryReset(_client, _settings).Returns(resetFailure);

		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBackReset();

		// Assert
		readBack.PackageRowsGone.Should().BeFalse();
		readBack.Warnings.Should().Contain(resetFailure);
		readBack.Warnings.Should().NotContain(warning => warning.Contains("database holds no leftover"));
	}

	[Test]
	[Description("A snapshot with no package to read back never claims the database holds no leftover package row.")]
	public void ReadBack_Should_Not_Claim_Package_Rows_Gone_When_No_Package_Was_Recorded() {
		// Arrange
		_before["SysPackageInInstalledApp"] = () => Answer(new { AppId, PackageName },
			new { AppId = OtherAppId, PackageName });

		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBack();

		// Assert
		readBack.PackageRowsGone.Should().BeFalse(because: "no SysPackage row was read back");
	}

	[Test]
	[Description("A runtime schema that cannot be read keeps the entity as a table owner, so the 'may survive' warning names it.")]
	public void ReadBack_Should_Keep_The_Table_Warning_When_The_Runtime_Schema_Cannot_Be_Read() {
		// Arrange
		_runtimeSchemaReader.GetByName(EntityName).Throws(new InvalidOperationException("schema not readable"));
		_clioGateway.IsCompatibleWith(Arg.Any<string>()).Returns(false);

		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBack();

		// Assert
		readBack.Warnings.Should().ContainSingle(warning => warning.Contains("may survive") && warning.Contains(EntityName));
	}

	[Test]
	[Description("Each schema page is requested ordered by Id ascending, so pages cannot overlap or skip rows.")]
	public void Snapshot_Should_Request_Schema_Pages_In_Id_Order() {
		// Act
		Verifier.Snapshot(AppCode);

		// Assert
		JsonElement id = _schemaQueries.Should().ContainSingle().Subject.GetProperty("columns").GetProperty("items")
			.GetProperty("Id");
		id.GetProperty("orderDirection").GetInt32().Should().Be(1, because: "1 is ascending");
		id.GetProperty("orderPosition").GetInt32().Should().Be(0, because: "Id is the only and first sort column");
		_schemaQueries[0].GetProperty("isPageable").GetBoolean().Should().BeTrue();
	}

	[Test]
	[Description("After the last page the read allows, a still-full page makes the snapshot warn that rows past that point are not read back.")]
	public void Snapshot_Should_Warn_When_The_Page_Limit_Is_Reached() {
		// Arrange
		int limit = ApplicationDeletionVerifier.MaxSchemaPages * ApplicationDeletionVerifier.SchemaPageSize;
		_schemaRows = ManySchemaRows(limit);

		// Act
		ApplicationDeletionSnapshot snapshot = Verifier.Snapshot(AppCode);

		// Assert
		_schemaQueries.Should().HaveCount(ApplicationDeletionVerifier.MaxSchemaPages);
		snapshot.Schemas.Should().HaveCount(limit);
		snapshot.Warnings.Should().ContainSingle(warning => warning.Contains($"at least {limit} schema rows")
			&& warning.Contains($"past the first {limit}"));
	}

	[Test]
	[Description("One row short of the page limit reads everything and draws no limit warning.")]
	public void Snapshot_Should_Not_Warn_Below_The_Page_Limit() {
		// Arrange
		int limit = ApplicationDeletionVerifier.MaxSchemaPages * ApplicationDeletionVerifier.SchemaPageSize;
		_schemaRows = ManySchemaRows(limit - 1);

		// Act
		ApplicationDeletionSnapshot snapshot = Verifier.Snapshot(AppCode);

		// Assert
		snapshot.Schemas.Should().HaveCount(limit - 1);
		snapshot.Warnings.Should().BeEmpty();
	}

	[Test]
	[Description("The read-back asks for the recorded schema Ids in groups of 500 and finds a leftover in the last group.")]
	public void ReadBack_Should_Query_Schema_Ids_In_Groups_Of_500() {
		// Arrange
		_schemaRows = ManySchemaRows(1001);
		string lastId = (string)_schemaRows[^1]["Id"];
		_leftoverSchemaIds = [lastId];

		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBack();

		// Assert
		_readBackSchemaQueries.Select(query => FilterIds(query).Count).Should().Equal(500, 500, 1);
		string lastName = (string)_schemaRows[^1]["Name"];
		readBack.Leftovers.Should().ContainSingle(leftover => leftover.Kind == "SysSchema"
			&& leftover.Name == lastName);
	}

	[Test]
	[Description("The snapshot resolves the name exactly as uninstall-app-remote does, without trimming it.")]
	public void Snapshot_Should_Not_Trim_The_Name() {
		// Act
		Action act = () => Verifier.Snapshot(" " + AppCode);

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*not found*",
			because: "the command matches the name as given, so a padded name finds no app there either");
	}

	[Test]
	[Description("The snapshot asks SysPackageInInstalledApp by the recorded package names and SysSchema by package, reading the manager and the replacement flag.")]
	public void Snapshot_Should_Send_The_Expected_Filters_And_Columns() {
		// Act
		Verifier.Snapshot(AppCode);

		// Assert
		JsonElement links = _requests.Single(query => query.GetProperty("rootSchemaName").GetString()
			== "SysPackageInInstalledApp");
		FilterValues(links, "SysPackage.Name").Should().Equal(PackageName);
		Columns(links).Should().Contain(["SysInstalledApp.Id", "SysPackage.Name"]);
		JsonElement schemas = _schemaQueries.Should().ContainSingle().Subject;
		FilterValues(schemas, "SysPackage.Name").Should().Equal(PackageName);
		FilterValues(schemas, "ManagerName").Should().BeEmpty(because: "every manager's rows are recorded");
		Columns(schemas).Should().Contain(["Id", "Name", "ManagerName", "ExtendParent"]);
		_packageResolver.Received(1).ReadApplicationPackages(_client, Arg.Any<IServiceUrlBuilder>(), AppId);
	}

	[Test]
	[Description("The read-back asks SysInstalledApp by the app Id and SysPackage by the recorded names.")]
	public void ReadBack_Should_Send_The_Expected_Filters() {
		// Act
		SnapshotUninstallReadBack();

		// Assert
		JsonElement app = _requests.Last(query => query.GetProperty("rootSchemaName").GetString() == "SysInstalledApp");
		FilterValues(app, "Id").Should().Equal(AppId);
		JsonElement package = _requests.Single(query => query.GetProperty("rootSchemaName").GetString() == "SysPackage");
		FilterValues(package, "Name").Should().Equal(PackageName);
	}

	[Test]
	[Description("With cliogate, a PostgreSQL 'does not exist' answer means no table, so no table warning.")]
	public void ReadBack_Should_Not_Warn_When_PostgreSql_Says_The_Table_Does_Not_Exist() {
		// Arrange
		_clioGateway.IsCompatibleWith(Arg.Any<string>()).Returns(true);
		_sqlScriptExecutor.Execute(Arg.Any<string>(), _client, _settings)
			.Returns("ExecuteSQL ERROR: 42P01: relation \"UsrHrDocumentType\" does not exist");

		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBack();

		// Assert
		readBack.Warnings.Should().BeEmpty();
	}

	[Test]
	[Description("With cliogate, an unrelated SQL error leaves the table unknown, so it is named as one that may survive.")]
	public void ReadBack_Should_Name_The_Table_When_Sql_Fails_For_Another_Reason() {
		// Arrange
		_clioGateway.IsCompatibleWith(Arg.Any<string>()).Returns(true);
		_sqlScriptExecutor.Execute(Arg.Any<string>(), _client, _settings)
			.Returns("ExecuteSQL ERROR: permission denied for table UsrHrDocumentType");

		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBack();

		// Assert
		readBack.Warnings.Should().ContainSingle(warning => warning.Contains("may survive") && warning.Contains(EntityName));
	}

	[Test]
	[Description("An entity name that is not a plain identifier is never put into SQL and is named as a table that may survive.")]
	public void ReadBack_Should_Not_Send_Sql_For_A_Name_That_Is_Not_A_Plain_Identifier() {
		// Arrange
		const string oddName = "Usr Odd;Name";
		_schemaRows = [SchemaRow(EntityId, oddName, EntityManager, extendParent: false)];
		_clioGateway.IsCompatibleWith(Arg.Any<string>()).Returns(true);

		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBack();

		// Assert
		_sqlScriptExecutor.DidNotReceiveWithAnyArgs().Execute(default!, default!, default!);
		readBack.Warnings.Should().ContainSingle(warning => warning.Contains("may survive") && warning.Contains(oddName));
	}

	[Test]
	[Description("A package read that throws is a redacted 'could not verify' warning carried into the read-back.")]
	public void ReadBack_Should_Carry_A_Redacted_Warning_When_The_Package_Read_Throws() {
		// Arrange
		_packageResolver.ReadApplicationPackages(Arg.Any<IApplicationClient>(), Arg.Any<IServiceUrlBuilder>(), AppId)
			.Throws(new InvalidOperationException("Request to http://user:secret@host/x failed"));

		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBack();

		// Assert
		readBack.Warnings.Should().Contain(warning => warning.Contains("Could not verify the application's packages"));
		readBack.Warnings.Should().NotContain(warning => warning.Contains("secret"));
	}

	[Test]
	[Description("A SysSchema read that fails is a redacted 'could not verify' warning carried into the read-back.")]
	public void ReadBack_Should_Carry_A_Redacted_Warning_When_The_Schema_Read_Fails() {
		// Arrange
		_client.ExecutePostRequest(SelectUrl, Arg.Is<string>(body => body.Contains("\"rootSchemaName\":\"SysSchema\"")),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Throws(new InvalidOperationException("Request to http://user:secret@host/x failed"));

		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBack();

		// Assert
		readBack.Warnings.Should().Contain(warning => warning.Contains($"Could not verify the schemas of package '{PackageName}'"));
		readBack.Warnings.Should().NotContain(warning => warning.Contains("secret"));
	}
}
