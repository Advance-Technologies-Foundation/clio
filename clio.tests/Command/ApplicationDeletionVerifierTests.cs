using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Clio.Command;
using Clio.Command.PackageCommand;
using Clio.Common;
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

	private IApplicationClient _client = null!;
	private IAppTargetPackageResolver _packageResolver = null!;
	private IClioGateway _clioGateway = null!;
	private ISqlScriptExecutor _sqlScriptExecutor = null!;
	private INavigationCacheResetter _cacheResetter = null!;
	private IFileDesignModeStateReader _fileDesignMode = null!;
	private IEnvironmentPackageFolderResolver _folderResolver = null!;
	private EnvironmentSettings _settings = null!;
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
		_before["SysSchema"] = () => Answer(
			new { Id = EntityId, Name = EntityName, ExtendParent = false },
			new { Id = ReplacementId, Name = ReplacementName, ExtendParent = true });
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
		Verifier = new ApplicationDeletionVerifier(_client, urls, _settings, _packageResolver, _clioGateway,
			_sqlScriptExecutor, _cacheResetter, _fileDesignMode, _folderResolver, Substitute.For<ILogger>());
	}

	private ApplicationDeletionVerifier Verifier { get; set; } = null!;

	private string Route(string body) {
		using JsonDocument document = JsonDocument.Parse(body);
		string root = document.RootElement.GetProperty("rootSchemaName").GetString() ?? string.Empty;
		Dictionary<string, Func<string>> answers = _uninstalled ? _after : _before;
		return answers.TryGetValue(root, out Func<string>? answer) ? answer() : Answer();
	}

	private static string Answer(params object[] rows) =>
		"""{"success":true,"rows":""" + JsonSerializer.Serialize(rows) + "}";

	private ApplicationDeletionReadBack SnapshotUninstallReadBack() {
		ApplicationDeletionSnapshot snapshot = Verifier.Snapshot(AppCode);
		_uninstalled = true;
		return Verifier.ReadBack(snapshot);
	}

	[Test]
	[Description("The snapshot resolves the app by code case-insensitively and records its own packages and entity schema rows.")]
	public void Snapshot_Should_Record_Packages_And_Entity_Schemas() {
		// Act
		ApplicationDeletionSnapshot snapshot = Verifier.Snapshot("usrhrdocument");

		// Assert
		snapshot.AppId.Should().Be(AppId);
		snapshot.Packages.Should().Equal(PackageName);
		snapshot.Schemas.Select(schema => (schema.Name, schema.OwnsTable)).Should()
			.BeEquivalentTo([(EntityName, true), (ReplacementName, false)]);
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
	[Description("A clean read-back reports no leftover and notes the configuration cache was reset.")]
	public void ReadBack_Should_Report_No_Leftover_When_Every_Row_Is_Gone() {
		// Act
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBack();

		// Assert
		readBack.Leftovers.Should().BeEmpty();
		readBack.DescribeLeftovers().Should().BeNull();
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
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBack();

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
		ApplicationDeletionReadBack readBack = SnapshotUninstallReadBack();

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
}
