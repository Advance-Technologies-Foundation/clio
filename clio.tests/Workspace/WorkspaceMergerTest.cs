using System;
using System.IO;
using System.IO.Abstractions.TestingHelpers;
using Clio.Common;
using Clio.Package;
using Clio.Workspaces;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Workspace;

[TestFixture]
[Category("Unit")]
[Property("Module", "Workspace")]
internal class WorkspaceMergerTest {

	#region Setup/Teardown

	#region SetUp and TearDown

	[SetUp]
	public void SetUp() {
		SetupDefaultMocks();
	}

	#endregion

	#endregion

	#region Fields: Private

	private IWorkspacePathBuilder _workspacePathBuilder;
	private IPackageArchiver _packageArchiver;
	private IPackageInstaller _packageInstaller;
	private IWorkingDirectoriesProvider _workingDirectoriesProvider;
	private MockFileSystem _fileSystem;
	private IFileSystem _clioFileSystemMock;
	private ILogger _logger;
	private EnvironmentSettings _testEnvironmentSettings;
	private WorkspaceMerger _workspaceMerger;

	#endregion

	#region Methods: Private

	private void SetupDefaultMocks() {
		_workspacePathBuilder = Substitute.For<IWorkspacePathBuilder>();
		_packageArchiver = Substitute.For<IPackageArchiver>();
		_packageInstaller = Substitute.For<IPackageInstaller>();
		_packageInstaller.Install(Arg.Any<string>(), Arg.Any<EnvironmentSettings>(), Arg.Any<PackageInstallOptions>(),
			Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<bool>()).Returns(true);
		_workingDirectoriesProvider = Substitute.For<IWorkingDirectoriesProvider>();
		_fileSystem = new MockFileSystem();
		_clioFileSystemMock = new FileSystem(_fileSystem);
		_logger = Substitute.For<ILogger>();

		_testEnvironmentSettings = new EnvironmentSettings {
			Uri = "https://test-environment.creatio.com/",
			Login = "Supervisor",
			Password = "Supervisor",
			IsNetCore = true
		};

		// Setup workspace path builder behavior
		_workspacePathBuilder.PackagesFolderPath.Returns("/path/to/packages");

		// Setup working directories provider to execute action with a temp directory
		_workingDirectoriesProvider
			.When(w => w.CreateTempDirectory(Arg.Any<Action<string>>()))
			.Do(callInfo => {
				Action<string> action = callInfo.ArgAt<Action<string>>(0);
				action("/temp");
			});

		_workspaceMerger = new WorkspaceMerger(_testEnvironmentSettings,
			_workspacePathBuilder,
			_packageArchiver,
			_packageInstaller,
			_workingDirectoriesProvider,
			_clioFileSystemMock,
			_logger);
	}

	#endregion

	#region Test Methods

	[Test]
	[Description("When the installer reports the merged installation as failed, MergeAndInstall throws naming the merged packages and does not log 'Installation completed successfully.', so merge-workspaces exits 1.")]
	public void MergeAndInstall_ShouldThrowAndNameThePackages_WhenTheInstallerReportsAFailure() {
		// Arrange
		string workspacePath = Path.Combine("/", "ws-merge-fail");
		string packagesPath = Path.Combine(workspacePath, "packages");
		_workspacePathBuilder.RootPath.Returns(workspacePath);
		_workspacePathBuilder.PackagesFolderPath.Returns(packagesPath);
		_fileSystem.Directory.CreateDirectory(Path.Combine(packagesPath, "UsrB"));
		_fileSystem.Directory.CreateDirectory(Path.Combine(packagesPath, "UsrA"));
		_packageInstaller.Install(Arg.Any<string>(), Arg.Any<EnvironmentSettings>(), Arg.Any<PackageInstallOptions>(),
			Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<bool>()).Returns(false);

		// Act
		Action act = () => _workspaceMerger.MergeAndInstall([workspacePath]);

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "the installer reported the installation as failed")
			.WithMessage("Merged workspace packages may not have been installed: UsrA, UsrB.",
				because: "the closing error names what was not installed; the installer has already logged why");
		_logger.DidNotReceive().WriteInfo("Installation completed successfully.");
	}

	[TestCase(false)]
	[TestCase(true)]
	[Description("MergeAndInstall hands the caller's allow-packages-only-backup choice to the installer of the merged archive.")]
	public void MergeAndInstall_ShouldPassAllowPackagesOnlyBackupToTheInstaller_WhenGiven(bool allow) {
		// Arrange
		string workspacePath = Path.Combine("/", "ws-merge-allow");
		string packagesPath = Path.Combine(workspacePath, "packages");
		_workspacePathBuilder.RootPath.Returns(workspacePath);
		_workspacePathBuilder.PackagesFolderPath.Returns(packagesPath);
		_fileSystem.Directory.CreateDirectory(Path.Combine(packagesPath, "UsrA"));

		// Act
		_workspaceMerger.MergeAndInstall([workspacePath], allowPackagesOnlyBackup: allow);

		// Assert
		_packageInstaller.Received(1).Install(Arg.Any<string>(), _testEnvironmentSettings,
			allowPackagesOnlyBackup: allow);
		_packageInstaller.ReceivedCalls().Should().ContainSingle(
			because: "the merged archive is installed once, with the caller's choice about a packages-only backup");
	}

	[Test]
	public void MergeAndInstall_WithValidWorkspaces_ShouldCallPackageInstallerWithMergedZip() {
		// Arrange
		string[] workspacePaths = ["/path/to/workspace1", "/path/to/workspace2"];
		const string tempDir = "/temp";
		string resultZipPath = Path.Combine(tempDir, "MergedCreatioPackages.zip");

		// Setup sequence of RootPath calls
		_workspacePathBuilder.RootPath.Returns(workspacePaths[0], workspacePaths[1]);

		// Setup sequence of PackagesFolderPath calls
		_workspacePathBuilder.PackagesFolderPath
							.Returns(Path.Combine(workspacePaths[0], "packages"),
								Path.Combine(workspacePaths[1], "packages"));

		foreach (string workspacePath in workspacePaths) {
			string packagesPath = Path.Combine(workspacePath, "packages");
			_fileSystem.Directory.CreateDirectory(workspacePath);
			_fileSystem.Directory.CreateDirectory(packagesPath);

			for (int i = 1; i <= 4; i++) {
				string packageDir = Path.Combine(packagesPath, $"testpkg_{i}");
				_fileSystem.Directory.CreateDirectory(packageDir);
			}
		}

		// Act
		_workspaceMerger.MergeAndInstall(workspacePaths);

		// Assert
		_packageInstaller.Received(1).Install(resultZipPath, _testEnvironmentSettings);
	}

	[Test]
	public void MergeAndInstall_WithDuplicatePackages_ShouldSkipDuplicates() {
		// Arrange
		string[] workspacePaths = ["/path/to/workspace1", "/path/to/workspace2"];
		foreach (string workspacePath in workspacePaths) {
			string packagesPath = Path.Combine(workspacePath, "packages");
			_fileSystem.Directory.CreateDirectory(workspacePath);
			_fileSystem.Directory.CreateDirectory(packagesPath);
		}

		_workspacePathBuilder.RootPath
							.Returns(workspacePaths[0], workspacePaths[1]);

		_workspacePathBuilder.PackagesFolderPath
							.Returns(Path.Combine(workspacePaths[0], "packages"),
								Path.Combine(workspacePaths[1], "packages"));

		// Set up common and unique package directories
		const string commonDir = "Common";
		const string unique1Dir = "Unique1";
		const string unique2Dir = "Unique2";

		_fileSystem.Directory.CreateDirectory(Path.Combine(workspacePaths[0], "packages", commonDir));
		_fileSystem.Directory.CreateDirectory(Path.Combine(workspacePaths[0], "packages", unique1Dir));
		_fileSystem.Directory.CreateDirectory(Path.Combine(workspacePaths[1], "packages", commonDir));
		_fileSystem.Directory.CreateDirectory(Path.Combine(workspacePaths[1], "packages", unique2Dir));

		// Act
		_workspaceMerger.MergeAndInstall(workspacePaths);

		// Assert
		// Verify that Pack is called exactly 3 times - once for each unique package
		_packageArchiver.Received(3).Pack(Arg.Any<string>(),
			Arg.Any<string>(),
			Arg.Is<bool>(x => x == true),
			Arg.Is<bool>(x => x == true));

		// Verify warning for duplicate package was logged
		_logger.Received(1).WriteWarning(Arg.Is<string>(s => s.Contains("already processed")));
	}

	[Test]
	public void MergeToZip_WithValidWorkspaces_ReturnsCorrectZipPath() {
		// Arrange
		string[] workspacePaths = ["/path/to/workspace1", "/path/to/workspace2"];
		const string outputPath = "/output";
		const string zipFileName = "TestMergedPackages";
		string expectedResultPath = Path.Combine(outputPath, $"{zipFileName}.zip");

		_workspacePathBuilder.RootPath
							.Returns(workspacePaths[0], workspacePaths[1]);

		_workspacePathBuilder.PackagesFolderPath
							.Returns(Path.Combine(workspacePaths[0], "packages"),
								Path.Combine(workspacePaths[1], "packages"));

		// Setup filesystem
		foreach (string workspacePath in workspacePaths) {
			string packagesPath = Path.Combine(workspacePath, "packages");
			_fileSystem.Directory.CreateDirectory(workspacePath);
			_fileSystem.Directory.CreateDirectory(packagesPath);

			// Add test package to each workspace
			string packageDir = Path.Combine(packagesPath, "TestPackage");
			_fileSystem.Directory.CreateDirectory(packageDir);
		}

		// Act
		_packageArchiver.When(w => w.ZipPackages(Arg.Any<string>(), Arg.Any<string>(), true))
						.Do(callInfo => { _clioFileSystemMock.CreateFile(callInfo.ArgAt<string>(1)); });
		string result = _workspaceMerger.MergeToZip(workspacePaths, outputPath, zipFileName);

		// Assert
		result.Should().Be(expectedResultPath);
		_fileSystem.File.Exists(expectedResultPath);
	}

	[Test]
	public void MergeAndInstall_WithNoWorkspacePaths_ThrowsArgumentException() {
		// Arrange
		string[] emptyWorkspacePaths = Array.Empty<string>();

		// Act & Assert
		Assert.Throws<ArgumentException>(() =>
			_workspaceMerger.MergeAndInstall(emptyWorkspacePaths));
	}

	[Test]
	public void MergeAndInstall_WithNonExistingWorkspace_ThrowsDirectoryNotFoundException() {
		// Arrange
		string[] workspacePaths = new[] {"/path/to/nonexistent"};

		// Act & Assert
		Action act = () => _workspaceMerger.MergeAndInstall(workspacePaths);
		act.Should().Throw<DirectoryNotFoundException>();
	}

	[Test]
	public void MergeToZip_WithNoPackagesFound_ThrowsInvalidOperationException() {
		// Arrange
		string[] workspacePaths = ["/path/to/workspace1", "/path/to/workspace2"];
		const string outputPath = "/output";
		const string zipFileName = "TestMergedPackages";

		_workspacePathBuilder.RootPath
							.Returns(workspacePaths[0], workspacePaths[1]);

		_workspacePathBuilder.PackagesFolderPath
							.Returns(Path.Combine(workspacePaths[0], "packages"),
								Path.Combine(workspacePaths[1], "packages"));

		// Setup filesystem with empty packages directories
		foreach (string workspacePath in workspacePaths) {
			string packagesPath = Path.Combine(workspacePath, "packages");
			_fileSystem.Directory.CreateDirectory(workspacePath);
			_fileSystem.Directory.CreateDirectory(packagesPath);
		}

		// Act & Assert
		Action act = () => _workspaceMerger.MergeToZip(workspacePaths, outputPath, zipFileName);
		act.Should().Throw<InvalidOperationException>();
	}

	#endregion

}
