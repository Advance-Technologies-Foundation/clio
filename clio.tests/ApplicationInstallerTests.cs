using Clio.Common;
using Clio.Package;
using Clio.Requests;
using Clio.Tests.Command;
using Clio.WebApplication;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;
using System;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace Clio.Tests;

[TestFixture]
// Module=Package to match AGENTS.md's clio/Package/ -> Package mapping: this fixture exercises
// ApplicationInstaller/BasePackageInstaller, so the targeted filter for a clio/Package/ change must select it
// together with InstallerFailureClassificationTests (GH-1299).
[NonParallelizable]
[Property("Module", "Package")]
internal class ApplicationInstallerTests : BaseClioModuleTests
{
	private bool _originalFailOnError;

	// Several cases switch the process-wide GlobalContext.FailOnError on. A case that inherits it requires a
	// success message its log does not contain, fails the installation and therefore does not restart, so the
	// flag is reset for every case - and the fixture is [NonParallelizable], because a fixture running in
	// parallel could still flip it mid-case (see InstallerFailureClassificationTests).
	public override void Setup() {
		base.Setup();
		_originalFailOnError = GlobalContext.FailOnError;
		GlobalContext.FailOnError = false;
	}

	public override void TearDown() {
		GlobalContext.FailOnError = _originalFailOnError;
		base.TearDown();
	}

	[Test]
	public void RestartApplicationAfterInstallPackageInNet6() {
		string packagePath = "T:\\TestClioPackage.gz";
		FileSystem.AddFile(packagePath, new System.IO.Abstractions.TestingHelpers.MockFileData(new byte[0]));
		EnvironmentSettings environmentSettings = new EnvironmentSettings();
		environmentSettings.IsNetCore = true;
		var applicationClientFactory = Substitute.For<IApplicationClientFactory>();
		var applicationClient = Substitute.For<IOwnedApplicationClient>();
		applicationClientFactory.CreateClient(Arg.Any<EnvironmentSettings>()).Returns(applicationClient);
		AnswerBackup(applicationClient);
		var application = Substitute.For<IApplication>();
		var packageArchiver = Substitute.For<IPackageArchiver>();
		var scriptExecutor = Substitute.For<ISqlScriptExecutor>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(Arg.Any<string>(), Arg.Any<EnvironmentSettings>())
			.Returns(callInfo => callInfo.ArgAt<string>(0));
		var applicationLogProvider = Substitute.For<IApplicationLogProvider>();
		var logger = Substitute.For<ILogger>();
		var packageLockManager = Substitute.For<IPackageLockManager>();
		var clioFileSystem = new FileSystem(FileSystem);
		ApplicationInstaller applicationInstaller = new ApplicationInstaller(applicationLogProvider,
			environmentSettings,
			applicationClientFactory,
			application,
			packageArchiver,
			scriptExecutor,
			serviceUrlBuilder,
			clioFileSystem,
			logger,
			packageLockManager,
			Substitute.For<IDesignNodeSessionGuard>()
		);
		applicationInstaller.Install(packagePath, environmentSettings);
		application.Received(1).Restart(Arg.Any<IApplicationClient>(), Arg.Any<EnvironmentSettings>());
	}


	[Test]
	public void RestartApplicationAfterInstallFolderInNet6() {
		string packageFolderPath = "T:\\TestClioPackageFolder";
		FileSystem.AddDirectory(packageFolderPath);
		EnvironmentSettings environmentSettings = new EnvironmentSettings();
		environmentSettings.IsNetCore = true;
		var applicationClientFactory = Substitute.For<IApplicationClientFactory>();
		var applicationClient = Substitute.For<IOwnedApplicationClient>();
		applicationClientFactory.CreateClient(Arg.Any<EnvironmentSettings>()).Returns(applicationClient);
		AnswerBackup(applicationClient);
		var application = Substitute.For<IApplication>();
		var packageArchiver = Substitute.For<IPackageArchiver>();
		packageArchiver.When(p => p.Pack(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>(),
			Arg.Any<bool>())).Do(callInfo => {
			FileSystem.AddEmptyFile(callInfo[1].ToString());
		});
		var scriptExecutor = Substitute.For<ISqlScriptExecutor>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(Arg.Any<string>(), Arg.Any<EnvironmentSettings>())
			.Returns(callInfo => callInfo.ArgAt<string>(0));
		var logger = Substitute.For<ILogger>();
		var packageLockManager = Substitute.For<IPackageLockManager>();
		var clioFileSystem = new FileSystem(FileSystem);
		var applicationLogProvider = Substitute.For<IApplicationLogProvider>();
		ApplicationInstaller applicationInstaller = new ApplicationInstaller(applicationLogProvider,
			environmentSettings,
			applicationClientFactory,
			application,
			packageArchiver,
			scriptExecutor,
			serviceUrlBuilder,
			clioFileSystem,
			logger,
			packageLockManager,
			Substitute.For<IDesignNodeSessionGuard>()
		);
		applicationInstaller.Install(packageFolderPath, environmentSettings);
		application.Received(1).Restart(Arg.Any<IApplicationClient>(), Arg.Any<EnvironmentSettings>());
	}

	[Test]
	public void CatchRestartApplicationErrorAfterInstallFolderInNet6() {
		string packageFolderPath = "T:\\TestClioPackageFolder";
		FileSystem.AddDirectory(packageFolderPath);
		EnvironmentSettings environmentSettings = new EnvironmentSettings();
		environmentSettings.IsNetCore = true;
		var applicationClientFactory = Substitute.For<IApplicationClientFactory>();
		var applicationClient = Substitute.For<IOwnedApplicationClient>();
		applicationClientFactory.CreateClient(Arg.Any<EnvironmentSettings>()).Returns(applicationClient);
		AnswerBackup(applicationClient);
		var application = Substitute.For<IApplication>();
		application.When(r => r.Restart(Arg.Any<IApplicationClient>(), Arg.Any<EnvironmentSettings>())).Do(_ => throw new Exception("Restart application exception"));
		var packageArchiver = Substitute.For<IPackageArchiver>();
		packageArchiver.When(p => p.Pack(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>(),
			Arg.Any<bool>())).Do(callInfo => {
			FileSystem.AddEmptyFile(callInfo[1].ToString());
		});
		var scriptExecutor = Substitute.For<ISqlScriptExecutor>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(Arg.Any<string>(), Arg.Any<EnvironmentSettings>())
			.Returns(callInfo => callInfo.ArgAt<string>(0));
		var logger = Substitute.For<ILogger>();
		var packageLockManager = Substitute.For<IPackageLockManager>();
		var clioFileSystem = new FileSystem(FileSystem);
		var applicationLogProvider = Substitute.For<IApplicationLogProvider>();
		ApplicationInstaller applicationInstaller = new ApplicationInstaller(applicationLogProvider,
			environmentSettings,
			applicationClientFactory,
			application,
			packageArchiver,
			scriptExecutor,
			serviceUrlBuilder,
			clioFileSystem,
			logger,
			packageLockManager,
			Substitute.For<IDesignNodeSessionGuard>()
		);
		Assert.DoesNotThrow(
			() => applicationInstaller.Install(packageFolderPath, environmentSettings)
		);
		application.Received(1).Restart(Arg.Any<IApplicationClient>(), Arg.Any<EnvironmentSettings>());
	}

	[Test]
	public void ReturnErrorApplicationErrorAfterInstallFolderInNet6() {
		string packageFolderPath = "T:\\TestClioPackageFolder";
		FileSystem.AddDirectory(packageFolderPath);
		EnvironmentSettings environmentSettings = new EnvironmentSettings();
		environmentSettings.IsNetCore = true;
		var applicationClientFactory = Substitute.For<IApplicationClientFactory>();
		var applicationClient = Substitute.For<IOwnedApplicationClient>();
		applicationClientFactory.CreateClient(Arg.Any<EnvironmentSettings>()).Returns(applicationClient);
		AnswerBackup(applicationClient);
		var application = Substitute.For<IApplication>();
		application.When(r => r.Restart(Arg.Any<IApplicationClient>(), Arg.Any<EnvironmentSettings>())).Do(_ => throw new Exception("Restart application exception"));
		var packageArchiver = Substitute.For<IPackageArchiver>();
		packageArchiver.When(p => p.Pack(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>(),
			Arg.Any<bool>())).Do(callInfo => {
			FileSystem.AddEmptyFile(callInfo[1].ToString());
		});
		var scriptExecutor = Substitute.For<ISqlScriptExecutor>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(Arg.Any<string>(), Arg.Any<EnvironmentSettings>())
			.Returns(callInfo => callInfo.ArgAt<string>(0));
		var logger = Substitute.For<ILogger>();
		var packageLockManager = Substitute.For<IPackageLockManager>();
		var clioFileSystem = new FileSystem(FileSystem);
		var applicationLogProvider = Substitute.For<IApplicationLogProvider>();
		applicationLogProvider.GetInstallationLog(Arg.Any<IApplicationClient>(), Arg.Any<EnvironmentSettings>()).Returns("SOME LOG WITHOUT SUCCESS MESSAGE");
		ApplicationInstaller applicationInstaller = new ApplicationInstaller(applicationLogProvider,
			environmentSettings,
			applicationClientFactory,
			application,
			packageArchiver,
			scriptExecutor,
			serviceUrlBuilder,
			clioFileSystem,
			logger,
			packageLockManager,
			Substitute.For<IDesignNodeSessionGuard>()
		);
		GlobalContext.FailOnError = true;
		bool result = applicationInstaller.Install(packageFolderPath, environmentSettings);
		logger.Received(1).WriteLine("Backup completed");
		result.Should().BeFalse(because: "the installation log lacks the success message");
	}

	[Test]
	public void ReturnSuccessIfApplicationLogContainsSuccessMessage() {
		string packageFolderPath = "T:\\TestClioPackageFolder";
		FileSystem.AddDirectory(packageFolderPath);
		EnvironmentSettings environmentSettings = new EnvironmentSettings();
		environmentSettings.IsNetCore = true;
		var applicationClientFactory = Substitute.For<IApplicationClientFactory>();
		var applicationClient = Substitute.For<IOwnedApplicationClient>();
		applicationClientFactory.CreateClient(Arg.Any<EnvironmentSettings>()).Returns(applicationClient);
		AnswerBackup(applicationClient);
		var application = Substitute.For<IApplication>();
		application.When(r => r.Restart(Arg.Any<IApplicationClient>(), Arg.Any<EnvironmentSettings>())).Do(_ => throw new Exception("Restart application exception"));
		var packageArchiver = Substitute.For<IPackageArchiver>();
		packageArchiver.When(p => p.Pack(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>(),
			Arg.Any<bool>())).Do(callInfo => {
			FileSystem.AddEmptyFile(callInfo[1].ToString());
		});
		var scriptExecutor = Substitute.For<ISqlScriptExecutor>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(Arg.Any<string>(), Arg.Any<EnvironmentSettings>())
			.Returns(callInfo => callInfo.ArgAt<string>(0));
		var logger = Substitute.For<ILogger>();
		var packageLockManager = Substitute.For<IPackageLockManager>();
		var clioFileSystem = new FileSystem(FileSystem);
		var applicationLogProvider = Substitute.For<IApplicationLogProvider>();
		applicationLogProvider.GetInstallationLog(Arg.Any<IApplicationClient>(), Arg.Any<EnvironmentSettings>()).Returns("appLication InstallEd successfully");
		ApplicationInstaller applicationInstaller = new ApplicationInstaller(applicationLogProvider,
			environmentSettings,
			applicationClientFactory,
			application,
			packageArchiver,
			scriptExecutor,
			serviceUrlBuilder,
			clioFileSystem,
			logger,
			packageLockManager,
			Substitute.For<IDesignNodeSessionGuard>()
		);
		GlobalContext.FailOnError = true;
		bool result = applicationInstaller.Install(packageFolderPath, environmentSettings);
		result.Should().BeTrue();
	}

	[Test]
	[Description("Install should use checkCompilationErrors flag when set to true and return success when response is successful")]
	public void InstallWithCheckCompilationErrorsTrueIncludesCheckConfigurationErrorsInRequestData() {
		string packagePath = "T:\\TestApp.gz";
		FileSystem.AddFile(packagePath, new System.IO.Abstractions.TestingHelpers.MockFileData(new byte[0]));
		EnvironmentSettings environmentSettings = new EnvironmentSettings();
		var applicationClientFactory = Substitute.For<IApplicationClientFactory>();
		var applicationClient = Substitute.For<IOwnedApplicationClient>();
		applicationClientFactory.CreateClient(Arg.Any<EnvironmentSettings>()).Returns(applicationClient);
		string capturedRequestData = null;
		applicationClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>())
			.Returns(callInfo => {
				capturedRequestData = callInfo.ArgAt<string>(1);
				return "{\"Success\":true}";
			});
		var application = Substitute.For<IApplication>();
		var packageArchiver = Substitute.For<IPackageArchiver>();
		var scriptExecutor = Substitute.For<ISqlScriptExecutor>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(Arg.Any<string>()).Returns(callInfo => callInfo.ArgAt<string>(0));
		var logger = Substitute.For<ILogger>();
		var packageLockManager = Substitute.For<IPackageLockManager>();
		var clioFileSystem = new FileSystem(FileSystem);
		var applicationLogProvider = Substitute.For<IApplicationLogProvider>();
		applicationLogProvider.GetInstallationLog(Arg.Any<IApplicationClient>(), Arg.Any<EnvironmentSettings>()).Returns("Application installed successfully");
		ApplicationInstaller applicationInstaller = new ApplicationInstaller(applicationLogProvider,
			environmentSettings,
			applicationClientFactory,
			application,
			packageArchiver,
			scriptExecutor,
			serviceUrlBuilder,
			clioFileSystem,
			logger,
			packageLockManager,
			Substitute.For<IDesignNodeSessionGuard>()
		);
		GlobalContext.FailOnError = true;
		bool result = applicationInstaller.Install(packagePath, environmentSettings, null, true);
		capturedRequestData.Should().Contain("\"CheckCompilationErrors\":true", because: "CheckCompilationErrors should be set to true in JSON");
		result.Should().BeTrue();
	}

	[Test]
	[Description("Install should include checkCompilationErrors flag as false when explicitly set to false and return success when response is successful")]
	public void InstallWithCheckCompilationErrorsFalseIncludesCheckConfigurationErrorsAsFalseInRequestData() {
		string packagePath = "T:\\TestApp.gz";
		FileSystem.AddFile(packagePath, new System.IO.Abstractions.TestingHelpers.MockFileData(new byte[0]));
		EnvironmentSettings environmentSettings = new EnvironmentSettings();
		var applicationClientFactory = Substitute.For<IApplicationClientFactory>();
		var applicationClient = Substitute.For<IOwnedApplicationClient>();
		applicationClientFactory.CreateClient(Arg.Any<EnvironmentSettings>()).Returns(applicationClient);
		string capturedRequestData = null;
		applicationClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>())
			.Returns(callInfo => {
				capturedRequestData = callInfo.ArgAt<string>(1);
				return "{\"Success\":true}";
			});
		var application = Substitute.For<IApplication>();
		var packageArchiver = Substitute.For<IPackageArchiver>();
		var scriptExecutor = Substitute.For<ISqlScriptExecutor>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(Arg.Any<string>()).Returns(callInfo => callInfo.ArgAt<string>(0));
		var logger = Substitute.For<ILogger>();
		var packageLockManager = Substitute.For<IPackageLockManager>();
		var clioFileSystem = new FileSystem(FileSystem);
		var applicationLogProvider = Substitute.For<IApplicationLogProvider>();
		applicationLogProvider.GetInstallationLog(Arg.Any<IApplicationClient>(), Arg.Any<EnvironmentSettings>()).Returns("Application installed successfully");
		ApplicationInstaller applicationInstaller = new ApplicationInstaller(applicationLogProvider,
			environmentSettings,
			applicationClientFactory,
			application,
			packageArchiver,
			scriptExecutor,
			serviceUrlBuilder,
			clioFileSystem,
			logger,
			packageLockManager,
			Substitute.For<IDesignNodeSessionGuard>()
		);
		GlobalContext.FailOnError = true;
		bool result = applicationInstaller.Install(packagePath, environmentSettings, null, false);
		capturedRequestData.Should().Contain("\"CheckCompilationErrors\":false", because: "checkCompilationErrors parameter was explicitly set to false");
		result.Should().BeTrue();
	}

	[Test]
	[Description("Install should not include checkCompilationErrors flag when not specified (null) and return success when response is successful")]
	public void InstallWithCheckCompilationErrorsNullExcludesCheckConfigurationErrorsFromRequestData() {
		string packagePath = "T:\\TestApp.gz";
		FileSystem.AddFile(packagePath, new System.IO.Abstractions.TestingHelpers.MockFileData(new byte[0]));
		EnvironmentSettings environmentSettings = new EnvironmentSettings();
		var applicationClientFactory = Substitute.For<IApplicationClientFactory>();
		var applicationClient = Substitute.For<IOwnedApplicationClient>();
		applicationClientFactory.CreateClient(Arg.Any<EnvironmentSettings>()).Returns(applicationClient);
		string capturedRequestData = null;
		applicationClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>())
			.Returns(callInfo => {
				capturedRequestData = callInfo.ArgAt<string>(1);
				return "{\"Success\":true}";
			});
		var application = Substitute.For<IApplication>();
		var packageArchiver = Substitute.For<IPackageArchiver>();
		var scriptExecutor = Substitute.For<ISqlScriptExecutor>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(Arg.Any<string>()).Returns(callInfo => callInfo.ArgAt<string>(0));
		var logger = Substitute.For<ILogger>();
		var packageLockManager = Substitute.For<IPackageLockManager>();
		var clioFileSystem = new FileSystem(FileSystem);
		var applicationLogProvider = Substitute.For<IApplicationLogProvider>();
		applicationLogProvider.GetInstallationLog(Arg.Any<IApplicationClient>(), Arg.Any<EnvironmentSettings>()).Returns("Application installed successfully");
		ApplicationInstaller applicationInstaller = new ApplicationInstaller(applicationLogProvider,
			environmentSettings,
			applicationClientFactory,
			application,
			packageArchiver,
			scriptExecutor,
			serviceUrlBuilder,
			clioFileSystem,
			logger,
			packageLockManager,
			Substitute.For<IDesignNodeSessionGuard>()
		);
		GlobalContext.FailOnError = true;
		bool result = applicationInstaller.Install(packagePath, environmentSettings, null, null);
		capturedRequestData.Should().NotContain("CheckCompilationErrors", because: "checkCompilationErrors parameter was not specified (null)");
		result.Should().BeTrue();
	}

	[Test]
	[Description("Install should throw a dedicated exception when Creatio returns invalid GZip archive failure in response error info.")]
	public void Install_Should_Throw_InvalidGZipArchiveInstallException_When_Response_ErrorInfo_Contains_Invalid_GZip_Exception() {
		// Arrange
		string packagePath = "T:\\Partner.gz";
		FileSystem.AddFile(packagePath, new System.IO.Abstractions.TestingHelpers.MockFileData(new byte[0]));
		EnvironmentSettings environmentSettings = new EnvironmentSettings();
		var applicationClientFactory = Substitute.For<IApplicationClientFactory>();
		var applicationClient = Substitute.For<IOwnedApplicationClient>();
		applicationClientFactory.CreateClient(Arg.Any<EnvironmentSettings>()).Returns(applicationClient);
		applicationClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>())
			.Returns("{\"success\":false,\"errorInfo\":{\"errorCode\":\"Terrasoft.Common.InvalidGZipArchiveException\",\"message\":\"Unable to open \\\"Partner.gz\\\". The file is invalid or corrupted.\"}}");
		AnswerBackup(applicationClient);
		var application = Substitute.For<IApplication>();
		var packageArchiver = Substitute.For<IPackageArchiver>();
		var scriptExecutor = Substitute.For<ISqlScriptExecutor>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(Arg.Any<string>(), Arg.Any<EnvironmentSettings>())
			.Returns(callInfo => callInfo.ArgAt<string>(0));
		var logger = Substitute.For<ILogger>();
		var packageLockManager = Substitute.For<IPackageLockManager>();
		var clioFileSystem = new FileSystem(FileSystem);
		var applicationLogProvider = Substitute.For<IApplicationLogProvider>();
		applicationLogProvider.GetInstallationLog(Arg.Any<IApplicationClient>(), Arg.Any<EnvironmentSettings>())
			.Returns(string.Empty);
		ApplicationInstaller applicationInstaller = new ApplicationInstaller(applicationLogProvider,
			environmentSettings,
			applicationClientFactory,
			application,
			packageArchiver,
			scriptExecutor,
			serviceUrlBuilder,
			clioFileSystem,
			logger,
			packageLockManager,
			Substitute.For<IDesignNodeSessionGuard>()
		);

		// Act
		Action act = () => applicationInstaller.Install(packagePath, environmentSettings);

		// Assert
		act.Should().Throw<InvalidGZipArchiveInstallException>()
			.WithMessage("*invalid or corrupted*",
				because: "structured Creatio error info should be enough to map invalid archives");
	}

	[Test]
	[Description("Install should throw a dedicated exception when Creatio logs an invalid GZip archive failure.")]
	public void Install_Should_Throw_InvalidGZipArchiveInstallException_When_Log_Contains_Invalid_GZip_Exception() {
		// Arrange
		string packagePath = "T:\\Partner.gz";
		FileSystem.AddFile(packagePath, new System.IO.Abstractions.TestingHelpers.MockFileData(new byte[0]));
		EnvironmentSettings environmentSettings = new EnvironmentSettings();
		var applicationClientFactory = Substitute.For<IApplicationClientFactory>();
		var applicationClient = Substitute.For<IOwnedApplicationClient>();
		applicationClientFactory.CreateClient(Arg.Any<EnvironmentSettings>()).Returns(applicationClient);
		applicationClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>())
			.Returns("{\"success\":false}");
		AnswerBackup(applicationClient);
		var application = Substitute.For<IApplication>();
		var packageArchiver = Substitute.For<IPackageArchiver>();
		var scriptExecutor = Substitute.For<ISqlScriptExecutor>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(Arg.Any<string>(), Arg.Any<EnvironmentSettings>())
			.Returns(callInfo => callInfo.ArgAt<string>(0));
		var logger = Substitute.For<ILogger>();
		var packageLockManager = Substitute.For<IPackageLockManager>();
		var clioFileSystem = new FileSystem(FileSystem);
		var applicationLogProvider = Substitute.For<IApplicationLogProvider>();
		applicationLogProvider.GetInstallationLog(Arg.Any<IApplicationClient>(), Arg.Any<EnvironmentSettings>())
			.Returns((string)null,
				"Terrasoft.Common.InvalidGZipArchiveException: Unable to open \"Partner.gz\". The file is invalid or corrupted.");
		ApplicationInstaller applicationInstaller = new ApplicationInstaller(applicationLogProvider,
			environmentSettings,
			applicationClientFactory,
			application,
			packageArchiver,
			scriptExecutor,
			serviceUrlBuilder,
			clioFileSystem,
			logger,
			packageLockManager,
			Substitute.For<IDesignNodeSessionGuard>()
		);

		// Act
		Action act = () => applicationInstaller.Install(packagePath, environmentSettings);

		// Assert
		act.Should().Throw<InvalidGZipArchiveInstallException>()
			.WithMessage("*InvalidGZipArchiveException*",
				because: "Creatio invalid archive errors should be preserved for command exit-code mapping");
	}

	[Test]
	[Description("Install should ignore invalid GZip archive errors that were already present before the current installation.")]
	public void Install_Should_Not_Throw_InvalidGZipArchiveInstallException_When_Invalid_GZip_Exception_Is_Only_In_Baseline_Log() {
		// Arrange
		string packagePath = "T:\\Partner.gz";
		FileSystem.AddFile(packagePath, new System.IO.Abstractions.TestingHelpers.MockFileData(new byte[0]));
		EnvironmentSettings environmentSettings = new EnvironmentSettings();
		var applicationClientFactory = Substitute.For<IApplicationClientFactory>();
		var applicationClient = Substitute.For<IOwnedApplicationClient>();
		applicationClientFactory.CreateClient(Arg.Any<EnvironmentSettings>()).Returns(applicationClient);
		applicationClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>())
			.Returns("{\"success\":false}");
		AnswerBackup(applicationClient);
		var application = Substitute.For<IApplication>();
		var packageArchiver = Substitute.For<IPackageArchiver>();
		var scriptExecutor = Substitute.For<ISqlScriptExecutor>();
		var serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(Arg.Any<string>(), Arg.Any<EnvironmentSettings>())
			.Returns(callInfo => callInfo.ArgAt<string>(0));
		var logger = Substitute.For<ILogger>();
		var packageLockManager = Substitute.For<IPackageLockManager>();
		var clioFileSystem = new FileSystem(FileSystem);
		var staleLog = "Terrasoft.Common.InvalidGZipArchiveException: Unable to open \"OldPartner.gz\".";
		var applicationLogProvider = Substitute.For<IApplicationLogProvider>();
		applicationLogProvider.GetInstallationLog(Arg.Any<IApplicationClient>(), Arg.Any<EnvironmentSettings>())
			.Returns(staleLog);
		ApplicationInstaller applicationInstaller = new ApplicationInstaller(applicationLogProvider,
			environmentSettings,
			applicationClientFactory,
			application,
			packageArchiver,
			scriptExecutor,
			serviceUrlBuilder,
			clioFileSystem,
			logger,
			packageLockManager,
			Substitute.For<IDesignNodeSessionGuard>()
		);
		bool result = true;

		// Act
		Action act = () => result = applicationInstaller.Install(packagePath, environmentSettings);

		// Assert
		act.Should().NotThrow(
			because: "only invalid archive errors written during the current install should affect exit-code mapping");
		result.Should().BeFalse(
			because: "the mocked install response still reports a general installation failure");
	}

	[Test]
	[Description("install-application asks CreateBackup first, with the InstalledAppInfo keys, because only that backup records the installed app it upgrades for restore-configuration; it does not ask CreatePackageBackup, and installs once the backup is confirmed.")]
	public void Install_ShouldAskCreateBackupWithTheInstalledAppInfoKeys_WhenInstallingAnApplication() {
		// Arrange
		ApplicationArrangement arrangement = ArrangeApplicationInstaller();

		// Act
		// The opt-in is set, so the absence of CreatePackageBackup below shows CreateBackup was taken on its own merit.
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings,
			allowPackagesOnlyBackup: true);

		// Assert
		result.Should().BeTrue(because: "the app-aware backup was confirmed and the installation succeeded");
		string body = BackupBodies(arrangement.Client, AppInfoBackupOperation)
			.Should().ContainSingle("one installation asks for one backup").Subject;
		JObject request = JObject.Parse(body);
		request.Properties().Select(property => property.Name).Should().Equal(
			["Name", "Code", "ZipPackageName", "LastUpdate"],
			"CreateBackup takes InstalledAppInfo, whose unnamed data members bind as written; the body was " + body);
		// FileInfo.Name keeps a Windows-style test path whole on macOS and Linux, so only the end is compared.
		request.Value<string>("ZipPackageName").Should().EndWith("TestApp.gz",
			"the archive is the one being installed");
		BackupBodies(arrangement.Client, PackageBackupOperation).Should().BeEmpty(
			because: "a packages-only backup keeps no installed-app records, so restore-configuration would lose them");
		arrangement.Logger.Received(1).WriteLine("Backup completed");
		PostedUrls(arrangement.Client).Should().Contain(url => url.EndsWith("/InstallAppFromFile", StringComparison.Ordinal),
			because: "a confirmed backup lets the installation run");
	}

	[Test]
	[Description("Without allow-packages-only-backup, CreateBackup's refusal of an archive whose packages carry more than one app's descriptor stops the application installation before its install request.")]
	public void Install_ShouldStopWithoutPackagesOnlyBackup_WhenCreateBackupRefusesSeveralApps() {
		// Arrange
		ApplicationArrangement arrangement = ArrangeApplicationInstaller(new SiteHttpResponse(200, SeveralAppsRefusal));

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings);

		// Assert
		result.Should().BeFalse(because: "the app-aware backup was refused and no packages-only backup was allowed");
		BackupBodies(arrangement.Client, PackageBackupOperation).Should().BeEmpty(
			because: "a packages-only backup needs the caller's explicit opt-in");
		PostedUrls(arrangement.Client).Should().NotContain(url => url.EndsWith("/InstallAppFromFile", StringComparison.Ordinal),
			because: "the application must not be installed without the backup it was asked to make");
		arrangement.Logger.Received(1).WriteError(Arg.Is<string>(line =>
			line.Contains("/CreateBackup: Two apps. [ValidateException]", StringComparison.Ordinal)
			&& line.Contains("pass --allow-packages-only-backup true", StringComparison.Ordinal)));
	}

	[Test]
	[Description("With allow-packages-only-backup, CreateBackup's refusal of several apps is replaced by one CreatePackageBackup request that sends only the lower-case zipPackageName, the one member Creatio binds, and the application installs once that backup is confirmed.")]
	public void Install_ShouldFallBackToCreatePackageBackup_WhenCreateBackupRefusesSeveralAppsAndPackagesOnlyIsAllowed() {
		// Arrange
		ApplicationArrangement arrangement = ArrangeApplicationInstaller(new SiteHttpResponse(200, SeveralAppsRefusal));

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings,
			allowPackagesOnlyBackup: true);

		// Assert
		result.Should().BeTrue(because: "the packages-only backup confirmed the backup");
		string body = BackupBodies(arrangement.Client, PackageBackupOperation)
			.Should().ContainSingle("the refused backup is replaced by one CreatePackageBackup request").Subject;
		JObject request = JObject.Parse(body);
		request.Properties().Select(property => property.Name).Should().Equal(["zipPackageName"],
			"Creatio reads the body case-sensitively, and a ZipPackageName left the archive name null; the body was "
			+ body);
		request.Value<string>("zipPackageName").Should().EndWith("TestApp.gz",
			"the archive is the one being installed");
		arrangement.Logger.Received(1).WriteWarning(Arg.Is<string>(line =>
			line.Contains("allow-packages-only-backup is set", StringComparison.Ordinal)
			&& line.Contains("not the installed-app records", StringComparison.Ordinal)));
		PostedUrls(arrangement.Client).Should().Contain(url => url.EndsWith("/InstallAppFromFile", StringComparison.Ordinal),
			because: "a confirmed backup lets the installation run");
	}

	[Test]
	[Description("A CreateBackup answered with success:false for another reason stops the application installation before its install request, with Creatio's reason, even when packages-only backups are allowed.")]
	public void Install_ShouldStopBeforeInstalling_WhenCreateBackupAnswersSuccessFalseForAnotherReason() {
		// Arrange
		ApplicationArrangement arrangement = ArrangeApplicationInstaller(new SiteHttpResponse(200,
			"{\"success\":false,\"errorInfo\":{\"errorCode\":\"SecurityException\",\"message\":\"No rights.\"}}"));

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings,
			allowPackagesOnlyBackup: true);

		// Assert
		result.Should().BeFalse(because: "Creatio said the backup failed");
		BackupBodies(arrangement.Client, PackageBackupOperation).Should().BeEmpty(
			because: "only the several-apps refusal may be replaced by a packages-only backup");
		PostedUrls(arrangement.Client).Should().NotContain(url => url.EndsWith("/InstallAppFromFile", StringComparison.Ordinal),
			because: "the application must not be installed without the backup it was asked to make");
		arrangement.Logger.Received(1).WriteError(
			"Package installation failed: the backup could not be created: No rights. [SecurityException]");
		arrangement.Logger.DidNotReceive().WriteLine("Backup completed");
	}

	// The installer posts the backup through the same client as the install: answer it as Creatio does for a
	// backup it made, so the case reaches the install answer it is about.
	private static void AnswerBackup(IApplicationClient client) =>
		client.ExecutePostRequest(Arg.Is<string>(url => url.Contains("Backup")), Arg.Any<string>(), Arg.Any<int>())
			.Returns(BackupCreated);

	private const string BackupCreated = "{\"success\":true}";

	private const string PackageBackupOperation = "/CreatePackageBackup";
	private const string AppInfoBackupOperation = "/CreateBackup";
	private const string SeveralAppsRefusal =
		"{\"success\":false,\"errorInfo\":{\"errorCode\":\"ValidateException\",\"message\":\"Two apps.\"}}";

	// Each backup operation gets its own answer, by default the one Creatio gives a backup it made.
	private ApplicationArrangement ArrangeApplicationInstaller(SiteHttpResponse appInfoBackupAnswer = null,
		SiteHttpResponse packageBackupAnswer = null) {
		string packagePath = "T:\\TestApp.gz";
		FileSystem.AddFile(packagePath, new System.IO.Abstractions.TestingHelpers.MockFileData(new byte[0]));
		EnvironmentSettings environmentSettings = new() { IsNetCore = true, Uri = "http://install-environment" };
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient, IStatusPreservingApplicationClient>();
		IStatusPreservingApplicationClient keeping = (IStatusPreservingApplicationClient)client;
		keeping.SendKeepingStatus(default, default, default, default, default, default, default)
			.ReturnsForAnyArgs(new SiteHttpResponse(200, "{\"success\":true}"));
		keeping.SendKeepingStatus(Arg.Any<SiteRequestVerb>(), Arg.Is<string>(url => url.EndsWith(PackageBackupOperation, StringComparison.Ordinal)),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<bool>())
			.Returns(packageBackupAnswer ?? new SiteHttpResponse(200, BackupCreated));
		keeping.SendKeepingStatus(Arg.Any<SiteRequestVerb>(), Arg.Is<string>(url => url.EndsWith(AppInfoBackupOperation, StringComparison.Ordinal)),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<bool>())
			.Returns(appInfoBackupAnswer ?? new SiteHttpResponse(200, BackupCreated));
		IApplicationClientFactory clientFactory = Substitute.For<IApplicationClientFactory>();
		clientFactory.CreateClient(Arg.Any<EnvironmentSettings>()).Returns(client);
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(Arg.Any<string>(), Arg.Any<EnvironmentSettings>())
			.Returns(callInfo => callInfo.ArgAt<string>(0));
		IApplicationLogProvider logProvider = Substitute.For<IApplicationLogProvider>();
		logProvider.GetInstallationLog(Arg.Any<IApplicationClient>(), Arg.Any<EnvironmentSettings>())
			.Returns("baseline\r\n", "baseline\r\nApplication installed successfully");
		ILogger logger = Substitute.For<ILogger>();
		ApplicationInstaller installer = new(logProvider, environmentSettings, clientFactory,
			Substitute.For<IApplication>(), Substitute.For<IPackageArchiver>(), Substitute.For<ISqlScriptExecutor>(),
			serviceUrlBuilder, new FileSystem(FileSystem), logger, Substitute.For<IPackageLockManager>(),
			Substitute.For<IDesignNodeSessionGuard>());
		return new ApplicationArrangement(installer, environmentSettings, packagePath, client, logger);
	}

	private static string[] PostedUrls(IOwnedApplicationClient client) =>
		[.. client.ReceivedCalls()
			.Where(call => call.GetMethodInfo().Name == nameof(IStatusPreservingApplicationClient.SendKeepingStatus))
			.Select(call => (string)call.GetArguments()[1])];

	private static string[] BackupBodies(IOwnedApplicationClient client, string operation) =>
		[.. client.ReceivedCalls()
			.Where(call => call.GetMethodInfo().Name == nameof(IStatusPreservingApplicationClient.SendKeepingStatus)
				&& ((string)call.GetArguments()[1]).EndsWith(operation, StringComparison.Ordinal))
			.Select(call => (string)call.GetArguments()[2])];

	private sealed record ApplicationArrangement(ApplicationInstaller Installer,
		EnvironmentSettings EnvironmentSettings, string PackagePath, IOwnedApplicationClient Client, ILogger Logger);
}
