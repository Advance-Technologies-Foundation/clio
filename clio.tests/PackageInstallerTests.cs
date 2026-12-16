using Clio.Common;
using Clio.Package;
using Clio.Requests;
using Clio.Tests.Command;
using Clio.WebApplication;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace Clio.Tests;

[TestFixture]
[NonParallelizable]
[Property("Module", "Package")]
internal class PackageInstallerTests : BaseClioModuleTests
{
	// Every backup URL the installers post to carries this, and no other request of an installation does.
	private const string BackupOperation = "Backup";

	// Every installer asks CreateBackup first, the backup that also records the installed app the archive upgrades,
	// and asks CreatePackageBackup only when CreateBackup refuses an archive that carries several apps and the caller
	// allows a packages-only backup.
	private const string FirstBackupOperation = "/CreateBackup";
	private const string FallbackBackupOperation = "/CreatePackageBackup";

	// What CreateBackup answers, under HTTP 200, for an archive whose packages carry more than one app's descriptor.
	private const string SeveralAppsReason = "More than one package contains an application descriptor.";
	private const string SeveralAppsRefusal = "{\"success\":false,\"errorInfo\":{\"errorCode\":\"ValidateException\","
		+ "\"message\":\"" + SeveralAppsReason + "\"}}";

	// What Creatio answers for a backup it made.
	private const string BackupCreated = "{\"success\":true}";

	private bool _originalFailOnError;

	// GlobalContext.FailOnError is process-wide; a value left by another fixture would make these cases
	// require a success message their logs do not contain.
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
	[Description("Install should keep package archive failures as a regular failed install without application-specific exception mapping.")]
	public void Install_Should_Not_Throw_InvalidGZipArchiveInstallException_When_Package_Log_Contains_Invalid_GZip_Exception() {
		// Arrange
		string packagePath = "T:\\Package.gz";
		FileSystem.AddFile(packagePath, new System.IO.Abstractions.TestingHelpers.MockFileData(new byte[0]));
		EnvironmentSettings environmentSettings = new EnvironmentSettings();
		var applicationClientFactory = Substitute.For<IApplicationClientFactory>();
		var applicationClient = Substitute.For<IOwnedApplicationClient>();
		applicationClientFactory.CreateClient(Arg.Any<EnvironmentSettings>()).Returns(applicationClient);
		applicationClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>())
			.Returns("{\"success\":false}");
		applicationClient.ExecutePostRequest(Arg.Is<string>(url => url.Contains(BackupOperation)), Arg.Any<string>(),
			Arg.Any<int>()).Returns(BackupCreated);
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
			.Returns(string.Empty,
				"Terrasoft.Common.InvalidGZipArchiveException: Unable to open \"Package.gz\". The file is invalid or corrupted.");
		PackageInstaller packageInstaller = new PackageInstaller(applicationLogProvider,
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
		Action act = () => result = packageInstaller.Install(packagePath, environmentSettings);

		// Assert
		act.Should().NotThrow(
			because: "exit code five is scoped to application installation");
		result.Should().BeFalse(
			because: "package installation should keep the existing general failed-install behavior");
	}

	[Test]
	[Description("ENG-102757: upload, backup, install, log reads and restart of one installation all go through one session, prepared by the design-node guard before the upload and followed by the wait for the restarted design node.")]
	public void Install_ShouldRunEveryStepThroughOneSession_WhenInstallingAPackage() {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller(installResponse: "{\"success\":true}");

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings);

		// Assert
		result.Should().BeTrue(because: "the installation service reported success");
		CallsTo(arrangement.ClientFactory, nameof(IApplicationClientFactory.CreateClient)).Should().Be(1,
			because: "one installation must log in once instead of once per step");
		// Order matters and NSubstitute's InOrder check cannot carry a reason: the session must be prepared
		// (StickySession obtained) before the first upload chunk, or that chunk lands on a common node.
		Received.InOrder(() => {
			arrangement.Guard.Prepare(arrangement.Session, arrangement.EnvironmentSettings);
			arrangement.Session.UploadFile(Arg.Any<string>(), arrangement.PackagePath);
		});
		arrangement.LogProvider.ReceivedCalls()
			.Select(call => call.GetArguments()[0])
			.Should().NotBeEmpty(because: "the installation log is read during the installation")
			.And.OnlyContain(client => ReferenceEquals(client, arrangement.Session),
				because: "the log is kept per node, so it must be read through the installation session");
		object[] restartArguments = arrangement.Application.ReceivedCalls()
			.Where(call => call.GetMethodInfo().Name == nameof(IApplication.Restart))
			.Select(call => call.GetArguments())
			.Should().ContainSingle(because: "a successful .NET installation restarts the application once")
			.Subject;
		restartArguments[0].Should().BeSameAs(arrangement.Session,
			because: "the restart must reach the node that installed the package, through the same session");
		restartArguments[1].Should().BeSameAs(arrangement.EnvironmentSettings,
			because: "the restart targets the environment of this installation, not the one the installer was built with");
		arrangement.Guard.ReceivedCalls()
			.Where(call => call.GetMethodInfo().Name == nameof(IDesignNodeSessionGuard.Prepare))
			.Select(call => call.GetArguments()[1])
			.Should().ContainSingle(because: "the session is prepared once per installation")
			.Which.Should().BeSameAs(arrangement.EnvironmentSettings,
				because: "the warm-up and the design-node probe must target the environment the package goes to");
		// The installation must not return while the restarted design node of a web farm is still going down,
		// or the next installation of the pipeline starts on it; InOrder cannot carry a reason.
		Received.InOrder(() => {
			arrangement.Application.Restart(arrangement.Session, arrangement.EnvironmentSettings);
			arrangement.Guard.WaitForRestartedDesignNode(arrangement.Session, arrangement.EnvironmentSettings);
		});
	}

	[Test]
	[Description("ENG-102757: when the session cannot be prepared (for example the login is rejected), nothing is uploaded and the failure reaches the caller.")]
	public void Install_ShouldNotUpload_WhenSessionPreparationFails() {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller(installResponse: "{\"success\":true}");
		arrangement.Guard
			.When(guard => guard.Prepare(arrangement.Session, arrangement.EnvironmentSettings))
			.Do(_ => throw new UnauthorizedAccessException("Unauthorized Supervisor"));

		// Act
		Action act = () => arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings);

		// Assert
		act.Should().Throw<UnauthorizedAccessException>(
			because: "a failed login surfaces exactly as it did on the first upload chunk before");
		CallsTo(arrangement.Session, nameof(IApplicationClient.UploadFile)).Should().Be(0,
			because: "nothing may be uploaded through a session that could not be prepared");
	}

	[Test]
	[Description("ENG-102757: a failed installation does not restart the application.")]
	public void Install_ShouldNotRestartApplication_WhenInstallationFails() {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller(installResponse: "{\"success\":false}");

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings);

		// Assert
		result.Should().BeFalse(because: "the installation service reported a failure");
		CallsTo(arrangement.Application, nameof(IApplication.Restart)).Should().Be(0,
			because: "a failed installation must not restart the application");
		CallsTo(arrangement.Guard, nameof(IDesignNodeSessionGuard.WaitForRestartedDesignNode)).Should().Be(0,
			because: "without a restart there is nothing to wait for");
	}

	[Test]
	[Description("ENG-102757 EC-4: a restart whose answer is lost (a connection reset by the stopping node) may still have happened, so the installation still waits for the restarted design node and still succeeds.")]
	public void Install_ShouldStillWaitForTheDesignNode_WhenTheRestartCallFails() {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller(installResponse: "{\"success\":true}");
		arrangement.Application
			.When(application => application.Restart(arrangement.Session, arrangement.EnvironmentSettings))
			.Do(_ => throw new System.Net.Http.HttpRequestException("connection reset"));

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings);

		// Assert
		result.Should().BeTrue(because: "the package is installed; only the restart answer was lost");
		arrangement.Logger.ReceivedCalls()
			.Where(call => call.GetMethodInfo().Name == nameof(ILogger.WriteLine))
			.Select(call => (string)call.GetArguments()[0])
			.Should().Contain(line => line.Contains("Error while restarting application"),
				because: "the arranged restart failure must actually have been raised and reported");
		CallsTo(arrangement.Guard, nameof(IDesignNodeSessionGuard.WaitForRestartedDesignNode)).Should().Be(1,
			because: "the next installation must not start on a design node that may be stopping");
	}

	[Test]
	[Description("ENG-102757: a failure while waiting for the restarted design node is reported as a warning and does not fail an installation that already succeeded.")]
	public void Install_ShouldWarnAndSucceed_WhenWaitingForTheDesignNodeFails() {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller(installResponse: "{\"success\":true}");
		arrangement.Guard
			.When(guard => guard.WaitForRestartedDesignNode(arrangement.Session, arrangement.EnvironmentSettings))
			.Do(_ => throw new System.Net.Http.HttpRequestException("gateway unreachable"));

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings);

		// Assert
		result.Should().BeTrue(because: "the package is installed before the wait starts");
		arrangement.Logger.ReceivedCalls()
			.Where(call => call.GetMethodInfo().Name == nameof(ILogger.WriteWarning))
			.Select(call => (string)call.GetArguments()[0])
			.Should().ContainSingle(because: "the operator must learn that the design node was not confirmed")
			.Which.Should().Contain("Could not wait for the design node",
				because: "the warning names the step that failed");
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("ENG-102757: on .NET Framework the restart that developer mode asks for goes through the installation session and is followed by the wait for the design node, but only after a successful installation.")]
	public void Install_ShouldRestartThroughTheSessionAndWait_WhenDeveloperModeIsOnOnNetFramework(bool succeeds) {
		// Arrange
		InstallerArrangement arrangement =
			ArrangeInstaller(installResponse: succeeds ? "{\"success\":true}" : "{\"success\":false}");
		arrangement.EnvironmentSettings.IsNetCore = false;
		arrangement.EnvironmentSettings.DeveloperModeEnabled = true;
		int expectedCalls = succeeds ? 1 : 0;

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings);

		// Assert
		result.Should().Be(succeeds, because: "the installation service decides the outcome");
		CallsTo(arrangement.Application, nameof(IApplication.Restart)).Should().Be(expectedCalls,
			because: "developer mode restarts .NET Framework after a successful installation only");
		CallsTo(arrangement.Guard, nameof(IDesignNodeSessionGuard.WaitForRestartedDesignNode)).Should().Be(expectedCalls,
			because: "every restart is followed by the wait for the restarted design node");
		if (succeeds) {
			// The order matters and NSubstitute's InOrder check cannot carry a reason: the wait must follow the
			// restart it waits for, through the same session.
			Received.InOrder(() => {
				arrangement.Application.Restart(arrangement.Session, arrangement.EnvironmentSettings);
				arrangement.Guard.WaitForRestartedDesignNode(arrangement.Session, arrangement.EnvironmentSettings);
			});
		}
	}

	private static int CallsTo(object substitute, string methodName) =>
		substitute.ReceivedCalls()
			.Count(call => call.GetMethodInfo().Name == methodName);

	[Test]
	[Description("A backup that cannot be created stops the installation with an [ERR] line that says so, so the caller's closing error is not the only line - one that names no reason.")]
	public void Install_ShouldLogWhyItStopped_WhenTheBackupCannotBeCreated() {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller(installResponse: "{\"success\":true}");
		arrangement.Session.ExecutePostRequest(Arg.Is<string>(url => url.Contains("Backup")), Arg.Any<string>(), Arg.Any<int>())
			.Returns(_ => throw new InvalidOperationException("backup refused by the server"));

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings);

		// Assert
		result.Should().BeFalse(because: "the installation does not run without the backup it was asked to create");
		arrangement.Logger.Received(1).WriteError(Arg.Is<string>(line =>
			line.StartsWith("Package installation failed: the backup could not be created: ", StringComparison.Ordinal)
			&& line.Contains("backup refused by the server", StringComparison.Ordinal)));
	}

	[Test]
	[Description("A refused installation records the site's answer with its own message")]
	public void Install_ShouldRecordTheSiteAnswer_WhenTheInstallServiceRefuses() {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller(
			"{\"success\":false,\"errorInfo\":{\"errorCode\":\"InstallException\",\"message\":\"Package UsrA depends on UsrB\"}}",
			installStatus: 200);
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin();

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings);

		// Assert
		result.Should().BeFalse();
		capture.Last.Should().BeEquivalentTo(new SiteResponse(200, "Package UsrA depends on UsrB", "InstallException",
			SiteResponse.JsonBody), because: "the site's own refusal is what the failed install reports");
	}

	[Test]
	[Description("An empty install answer with a failure status fails the installation, where it used to read as success")]
	public void Install_ShouldFail_WhenTheAnswerIsEmptyWithAFailureStatus() {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller(string.Empty, installStatus: 504);
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin();

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings);

		// Assert
		result.Should().BeFalse(because: "the site said the installation request failed");
		capture.Last.Should().BeEquivalentTo(new SiteResponse(504, null, null, SiteResponse.EmptyBody));
		CallsTo(arrangement.Application, nameof(IApplication.Restart)).Should().Be(0,
			because: "a failed installation must not restart the application");
	}

	[Test]
	[Description("An install answered with an HTML page records the site's answer before the parse failure leaves")]
	public void Install_ShouldRecordTheSiteAnswer_WhenTheAnswerIsAnHtmlPage() {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller(
			"<html><head><title>502 - Bad Gateway</title></head></html>", installStatus: 502);
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin();

		// Act
		bool succeeded;
		try {
			succeeded = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings);
		}
		catch (Exception) {
			succeeded = false;
		}

		// Assert
		succeeded.Should().BeFalse();
		capture.Last.Should().BeEquivalentTo(new SiteResponse(502, null, null, SiteResponse.HtmlBody));
	}

	[TestCase(504, TestName = "Install_ShouldReportNotConfirmed_WhenA504AnswersEvenIfTheLogSaysInstalled")]
	[TestCase(502, TestName = "Install_ShouldReportNotConfirmed_WhenA502AnswersEvenIfTheLogSaysInstalled")]
	[TestCase(503, TestName = "Install_ShouldReportNotConfirmed_WhenA503AnswersEvenIfTheLogSaysInstalled")]
	[Description("An empty 5xx is never turned into a success by a log line: the log window is bounded by time, not by this run, so a stale or another run's line could forge it. The install is reported as not confirmed instead.")]
	public void Install_ShouldReportNotConfirmed_WhenA5xxAnswersEvenIfTheLogSaysInstalled(int status) {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller(string.Empty, installStatus: status,
			logAfterInstall: "baseline\r\nApplication installed successfully\r\n");
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin();

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings);

		// Assert
		result.Should().BeFalse(because: "a line in a shared log cannot prove this installation finished");
		capture.Last.Should().BeEquivalentTo(new SiteResponse(status, null, null, SiteResponse.EmptyBody));
		arrangement.Logger.Received(1).WriteError(Arg.Is<string>(line =>
			line.StartsWith("Package installation failed: not confirmed", StringComparison.Ordinal)
			&& line.Contains($"HTTP {status}", StringComparison.Ordinal)
			&& line.Contains("may still be running", StringComparison.Ordinal)));
		CallsTo(arrangement.Application, nameof(IApplication.Restart)).Should().Be(0);
	}

	[Test]
	[Description("A gateway HTML page with a 5xx is reported as a not confirmed installation, not as a parser exception")]
	public void Install_ShouldReportNotConfirmed_WhenA5xxAnswersWithAnHtmlPage() {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller("<html><head><title>504 Gateway Time-out</title></head></html>",
			installStatus: 504);
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin();

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings);

		// Assert
		result.Should().BeFalse();
		capture.Last.Should().BeEquivalentTo(new SiteResponse(504, null, null, SiteResponse.HtmlBody));
		arrangement.Logger.Received(1).WriteError(Arg.Is<string>(line =>
			line.StartsWith("Package installation failed: not confirmed", StringComparison.Ordinal)));
	}

	[Test]
	[Description("A 413 with no service verdict refused the install request without processing it: the package was not installed, yet the upload before it keeps the call's side effect unknown")]
	public void Install_ShouldSayNotInstalled_WhenA413RefusesWithNoVerdict() {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller(string.Empty, installStatus: 413);
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin(soleWriteCall: true);

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings);

		// Assert
		result.Should().BeFalse();
		capture.Last.Should().BeEquivalentTo(new SiteResponse(413, null, null, SiteResponse.EmptyBody));
		capture.LastProvesNothingApplied.Should().BeFalse(
			because: "the upload and backup wrote before the install request, so the call did write something");
		arrangement.Logger.Received(1).WriteError(Arg.Is<string>(line =>
			line.Contains("refused the installation request without processing it (HTTP 413)", StringComparison.Ordinal)
			&& line.Contains("the package was not installed", StringComparison.Ordinal)));
	}

	[TestCase(404, TestName = "Install_ShouldNotClaimNotInstalled_WhenA404RefusesWithNoVerdict")]
	[TestCase(403, TestName = "Install_ShouldNotClaimNotInstalled_WhenA403RefusesWithNoVerdict")]
	[TestCase(401, TestName = "Install_ShouldNotClaimNotInstalled_WhenA401RefusesWithNoVerdict")]
	[Description("A 404 may come from the installer itself and a 403 from a gateway after the backend ran, so neither proves nothing was installed")]
	public void Install_ShouldNotClaimNotInstalled_WhenTheStatusProvesNothing(int status) {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller(string.Empty, installStatus: status);
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin();

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings);

		// Assert
		result.Should().BeFalse();
		arrangement.Logger.Received(1).WriteError(Arg.Is<string>(line =>
			line.Contains($"refused the installation request with HTTP {status}", StringComparison.Ordinal)
			&& line.Contains("which does not prove nothing was installed", StringComparison.Ordinal)));
	}

	[Test]
	[Description("A gateway answer is still a failure when this run's log does not confirm the install")]
	public void Install_ShouldFail_WhenAGatewayAnswersAndTheLogDoesNotConfirm() {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller(string.Empty, installStatus: 504,
			logAfterInstall: "baseline\r\nInstalling package UsrA\r\n");
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin();

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings);

		// Assert
		result.Should().BeFalse();
		capture.Last.Should().BeEquivalentTo(new SiteResponse(504, null, null, SiteResponse.EmptyBody));
	}

	[TestCase(200, TestName = "Install_ShouldRecordNothing_WhenTheInstallSucceedsWith200")]
	[TestCase(null, TestName = "Install_ShouldRecordNothing_WhenTheClientDoesNotKeepTheStatus")]
	[Description("A successful installation records nothing")]
	public void Install_ShouldRecordNothing_WhenTheInstallSucceeds(int? status) {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller("{\"success\":true}", status);
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin();

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings);

		// Assert
		result.Should().BeTrue();
		capture.Last.Should().BeNull();
	}

	[Test]
	[Description("push-pkg asks CreateBackup first, with the keys of InstalledAppInfo: it is the backup that also records the installed app the archive upgrades, which restore-configuration needs to put that app back. CreatePackageBackup is not asked when CreateBackup confirms the backup.")]
	public void Install_ShouldAskCreateBackupWithTheInstalledAppInfoKeys_WhenInstallingAPackage() {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller(installResponse: "{\"success\":true}");

		// Act
		// The opt-in is set, so the absence of CreatePackageBackup below shows CreateBackup was taken on its own merit.
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings,
			allowPackagesOnlyBackup: true);

		// Assert
		result.Should().BeTrue(because: "CreateBackup confirmed the backup");
		string body = PostedBodies(arrangement.Session, FirstBackupOperation)
			.Should().ContainSingle(because: "one installation asks for one backup").Subject;
		JObject request = JObject.Parse(body);
		request.Properties().Select(property => property.Name).Should().Equal(
			["Name", "Code", "ZipPackageName", "LastUpdate"],
			"Creatio reads the body case-sensitively, and CreateBackup binds these names; the body was " + body);
		// FileInfo.Name keeps a Windows-style test path whole on macOS and Linux, so only the ends are compared.
		request.Value<string>("Name").Should().EndWith("Package", "the package code names the app to back up");
		request.Value<string>("Code").Should().Be(request.Value<string>("Name"), "both name the same package");
		request.Value<string>("ZipPackageName").Should().EndWith("Package.gz", "the archive is the one being installed");
		request.Value<int>("LastUpdate").Should().Be(0, "clio has always sent 0 here");
		PostedBodies(arrangement.Session, FallbackBackupOperation).Should().BeEmpty(
			because: "the packages-only backup would lose the installed app's record, status and package links");
		arrangement.Logger.Received(1).WriteLine("Backup completed");
	}

	[Test]
	[Description("CreateBackup refuses an archive whose packages carry more than one app's descriptor (HTTP 200, success:false, ValidateException). With allow-packages-only-backup clio then asks CreatePackageBackup with the lower-case zipPackageName, says what that backup does not keep, and installs once it is confirmed.")]
	public void Install_ShouldFallBackToCreatePackageBackup_WhenCreateBackupRefusesSeveralAppsAndPackagesOnlyIsAllowed() {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller(installResponse: "{\"success\":true}",
			backupResponse: SeveralAppsRefusal);

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings,
			allowPackagesOnlyBackup: true);

		// Assert
		result.Should().BeTrue(because: "the packages-only backup confirmed the backup");
		string body = PostedBodies(arrangement.Session, FallbackBackupOperation)
			.Should().ContainSingle(because: "the refused backup is replaced by one CreatePackageBackup request").Subject;
		JObject request = JObject.Parse(body);
		request.Properties().Select(property => property.Name).Should().Equal(["zipPackageName"],
			"Creatio reads the body case-sensitively, and a ZipPackageName left the archive name null; the body was "
			+ body);
		request.Value<string>("zipPackageName").Should().EndWith("Package.gz",
			"the archive is the one being installed");
		arrangement.Logger.Received(1).WriteWarning(Arg.Is<string>(line =>
			line.Contains("/CreateBackup: " + SeveralAppsReason + " [ValidateException]", StringComparison.Ordinal)
			&& line.Contains("allow-packages-only-backup is set", StringComparison.Ordinal)
			&& line.Contains("/CreatePackageBackup instead", StringComparison.Ordinal)
			&& line.Contains("one is refusing an archive whose packages carry more than one app's descriptor", StringComparison.Ordinal)
			&& line.Contains("not the installed-app records", StringComparison.Ordinal)));
		arrangement.Logger.Received(1).WriteLine("Backup completed");
		PostedUrls(arrangement.Session).Count(IsInstallRequest).Should().Be(1,
			because: "a confirmed backup lets the installation run");
	}

	[Test]
	[Description("Without allow-packages-only-backup, CreateBackup's refusal of an archive whose packages carry more than one app's descriptor stops the installation: a packages-only backup keeps no installed-app records, so it is made only on an explicit opt-in.")]
	public void Install_ShouldStopWithoutPackagesOnlyBackup_WhenCreateBackupRefusesSeveralApps() {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller(installResponse: "{\"success\":true}",
			backupResponse: SeveralAppsRefusal, backupStatus: 200);
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin();

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings);

		// Assert
		result.Should().BeFalse(because: "the app-aware backup was refused and no packages-only backup was allowed");
		PostedBodies(arrangement.Session, FallbackBackupOperation).Should().BeEmpty(
			because: "a packages-only backup needs the caller's explicit opt-in");
		PostedUrls(arrangement.Session).Should().NotContain(url => IsInstallRequest(url),
			because: "the package must not be installed without the backup it was asked to make");
		arrangement.Logger.Received(1).WriteError(Arg.Is<string>(line =>
			line.StartsWith("Package installation failed: the environment refused the app-aware backup at ",
				StringComparison.Ordinal)
			&& line.Contains("/CreateBackup: " + SeveralAppsReason + " [ValidateException]", StringComparison.Ordinal)
			&& line.Contains("The package was not installed.", StringComparison.Ordinal)
			&& line.Contains("Where the command offers them, pass", StringComparison.Ordinal)
			&& line.Contains("pass --allow-packages-only-backup true (MCP: allow-packages-only-backup)", StringComparison.Ordinal)
			&& line.Contains("or --skip-backup true to install with none", StringComparison.Ordinal)));
		arrangement.Logger.DidNotReceive().WriteWarning(Arg.Any<string>());
		capture.Last.Should().NotBeNull(because: "the refused backup answer is what the site said");
	}

	[Test]
	[Description("When CreatePackageBackup, asked after CreateBackup refused several apps, refuses too, the installation stops with its reason.")]
	public void Install_ShouldStop_WhenTheFallbackBackupAnswersSuccessFalse() {
		// Arrange
		const string reason = "Package file was not found.";
		InstallerArrangement arrangement = ArrangeInstaller(installResponse: "{\"success\":true}",
			backupResponse: SeveralAppsRefusal,
			fallbackBackupResponse: "{\"success\":false,\"errorInfo\":{\"message\":\"" + reason + "\"}}");

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings,
			allowPackagesOnlyBackup: true);

		// Assert
		result.Should().BeFalse(because: "CreatePackageBackup said the backup failed");
		PostedUrls(arrangement.Session).Should().NotContain(url => IsInstallRequest(url),
			because: "the package must not be installed without the backup it was asked to make");
		arrangement.Logger.Received(1).WriteError(
			$"Package installation failed: the backup could not be created: {reason}");
	}

	[TestCase(200, "{\"success\":false,\"errorInfo\":{\"errorCode\":\"SecurityException\",\"message\":\"No rights.\"}}",
		"No rights. [SecurityException]")]
	[TestCase(200, "{\"success\":false,\"errorInfo\":{\"message\":\"Package file was not found.\"}}",
		"Package file was not found.")]
	[TestCase(403, "{\"success\":false,\"errorInfo\":{\"errorCode\":\"ValidateException\",\"message\":\"Denied.\"}}",
		"Denied. [ValidateException]")]
	[Description("Only CreateBackup's refusal of several apps - HTTP 200 with ValidateException - is replaced; any other refusal is the answer, and the installation stops with its reason without asking CreatePackageBackup.")]
	public void Install_ShouldNotFallBack_WhenCreateBackupRefusesForAnotherReason(int status, string body,
		string described) {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller(installResponse: "{\"success\":true}",
			backupResponse: body, backupStatus: status);

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings,
			allowPackagesOnlyBackup: true);

		// Assert
		result.Should().BeFalse(because: "CreateBackup said the backup failed");
		PostedBodies(arrangement.Session, FallbackBackupOperation).Should().BeEmpty(
			because: "a packages-only backup would hide the reason and lose the installed app's record");
		arrangement.Logger.Received(1).WriteError(
			$"Package installation failed: the backup could not be created: {described}");
	}

	[Test]
	[Description("CreateBackup exists on every Creatio clio supports, so a plain 404 from it stops the installation instead of falling back to CreatePackageBackup.")]
	public void Install_ShouldStopWithoutFallingBack_WhenCreateBackupAnswers404() {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller(installResponse: "{\"success\":true}",
			backupResponse: string.Empty, backupStatus: 404);

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings,
			allowPackagesOnlyBackup: true);

		// Assert
		result.Should().BeFalse(because: "the backup operation did not answer");
		PostedBodies(arrangement.Session, FallbackBackupOperation).Should().BeEmpty(
			because: "a 404 from CreateBackup is no missing operation");
		arrangement.Logger.Received(1).WriteError("Package installation failed: the backup was not confirmed - the "
			+ "environment answered the backup request with HTTP 404 and no service response, so the package "
			+ "was not installed.");
	}

	[TestCase(404, "")]
	[TestCase(200, BackupCreated)]
	[TestCase(200, SeveralAppsRefusal)]
	[Description("An answer reached through a redirect - a sign-in or gateway page - proves nothing about the backup: a success:true does not confirm a backup, and a refusal does not show CreateBackup refused the archive. clio stops without asking CreatePackageBackup.")]
	public void Install_ShouldStopWithoutFallingBack_WhenTheBackupAnswerCameAfterARedirect(int status, string body) {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller(installResponse: "{\"success\":true}",
			backupResponse: body, backupStatus: status, backupRedirected: true);
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin();

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings,
			allowPackagesOnlyBackup: true);

		// Assert
		result.Should().BeFalse(because: "a redirected answer neither confirms a backup nor refuses it");
		PostedBodies(arrangement.Session, FallbackBackupOperation).Should().BeEmpty(
			because: "only CreateBackup's own refusal of several apps is replaced");
		PostedUrls(arrangement.Session).Should().NotContain(url => IsInstallRequest(url),
			because: "an unconfirmed backup stops the installation");
		arrangement.Logger.Received(1).WriteError("Package installation failed: the backup was not confirmed - the "
			+ "environment answered the backup request only after a redirect, which proves nothing about it, so the "
			+ "package was not installed.");
		arrangement.Logger.DidNotReceive().WriteLine("Backup completed");
		capture.Last.Should().NotBeNull(because: "the refused backup answer is what the site said");
		capture.Last.Status.Should().Be(status, because: "the recorded answer keeps the status the site sent");
	}

	[Test]
	[Description("When CreateBackup refuses several apps and the fallback CreatePackageBackup request itself fails in transport, the installation stops with that error and no install request is sent.")]
	public void Install_ShouldStop_WhenTheFallbackBackupRequestThrows() {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller(installResponse: "{\"success\":true}",
			backupResponse: SeveralAppsRefusal, backupStatus: 200);
		((IStatusPreservingApplicationClient)arrangement.Session).SendKeepingStatus(Arg.Any<SiteRequestVerb>(),
				Arg.Is<string>(url => url.EndsWith(FallbackBackupOperation, StringComparison.Ordinal)),
				Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<bool>())
			.Returns(_ => throw new System.Net.Http.HttpRequestException("The connection was reset."));

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings,
			allowPackagesOnlyBackup: true);

		// Assert
		result.Should().BeFalse(because: "the fallback backup was never answered");
		PostedUrls(arrangement.Session).Should().NotContain(url => IsInstallRequest(url),
			because: "the package must not be installed without its backup");
		arrangement.Logger.Received(1).WriteError(Arg.Is<string>(line =>
			line.StartsWith("Package installation failed: the backup could not be created: ", StringComparison.Ordinal)
			&& line.Contains("The connection was reset.", StringComparison.Ordinal)));
		arrangement.Logger.DidNotReceive().WriteLine("Backup completed");
	}

	[Test]
	[Description("Backup completed is written only after Creatio confirms the backup, and the installation follows.")]
	public void Install_ShouldReportTheBackupAndInstall_WhenCreatioConfirmsTheBackup() {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller(installResponse: "{\"success\":true}", backupStatus: 200);

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings);

		// Assert
		result.Should().BeTrue(because: "Creatio confirmed the backup and the installation");
		arrangement.Logger.Received(1).WriteLine("Backup completed");
		PostedUrls(arrangement.Session).Count(IsInstallRequest).Should().Be(1,
			because: "a confirmed backup lets the installation run");
	}

	[TestCase(200)]
	[TestCase(403)]
	[Description("A backup Creatio answers with success:false - 200 when it threw, 403 without the rights - stops the installation before the install request, gives the service's reason, and is recorded as the site's answer.")]
	public void Install_ShouldStopBeforeInstalling_WhenTheBackupAnswersSuccessFalse(int status) {
		// Arrange
		const string reason = "Insufficient permissions to back up packages.";
		InstallerArrangement arrangement = ArrangeInstaller(installResponse: "{\"success\":true}",
			backupResponse: "{\"success\":false,\"errorInfo\":{\"errorCode\":\"SecurityException\",\"message\":\""
				+ reason + "\"}}",
			backupStatus: status);
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin();

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings);

		// Assert
		result.Should().BeFalse(because: "Creatio said the backup failed");
		PostedUrls(arrangement.Session).Should().NotContain(url => IsInstallRequest(url),
			because: "the package must not be installed without the backup it was asked to make");
		arrangement.Logger.Received(1).WriteError(
			$"Package installation failed: the backup could not be created: {reason} [SecurityException]");
		arrangement.Logger.DidNotReceive().WriteLine("Backup completed");
		capture.Last.Should().BeEquivalentTo(new SiteResponse(status, reason, "SecurityException", SiteResponse.JsonBody),
			because: "the site's refusal of the backup is what the failed install reports");
	}

	[Test]
	[Description("A success:false answer with no errorInfo still stops the installation, with a line that says no reason was given.")]
	public void Install_ShouldStop_WhenTheBackupAnswersSuccessFalseWithoutAReason() {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller(installResponse: "{\"success\":true}",
			backupResponse: "{\"success\":false}");

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings);

		// Assert
		result.Should().BeFalse(because: "Creatio said the backup failed");
		arrangement.Logger.Received(1).WriteError("Package installation failed: the backup could not be created: "
			+ "the environment answered success:false and gave no reason");
	}

	[TestCase("<html><body>Bad gateway</body></html>", 200)]
	[TestCase("", 200)]
	[TestCase("{\"result\":true}", 200)]
	[TestCase("{\"success\":\"true\"}", 200)]
	[TestCase("<html><body>Bad gateway</body></html>", null)]
	[Description("A backup answer that is not a service response - a page, an empty body, JSON without a boolean success - stops the installation as not confirmed, with or without a status.")]
	public void Install_ShouldStop_WhenTheBackupAnswerIsNotAServiceResponse(string body, int? status) {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller(installResponse: "{\"success\":true}",
			backupResponse: body, backupStatus: status);
		string statusText = status is int known ? $" (HTTP {known})" : string.Empty;

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings);

		// Assert
		result.Should().BeFalse(because: "nothing in the answer confirms that a backup was made");
		PostedUrls(arrangement.Session).Should().NotContain(url => IsInstallRequest(url),
			because: "an unconfirmed backup stops the installation");
		arrangement.Logger.Received(1).WriteError("Package installation failed: the backup was not confirmed - the "
			+ $"environment's answer to the backup request{statusText} is not a service response, so the package was "
			+ "not installed.");
		arrangement.Logger.DidNotReceive().WriteLine("Backup completed");
	}

	[TestCase(504)]
	[TestCase(403)]
	[Description("A failure status with no verdict of the service stops the installation.")]
	public void Install_ShouldStop_WhenTheBackupFailsWithAStatusAndNoVerdict(int status) {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller(installResponse: "{\"success\":true}",
			backupResponse: string.Empty, backupStatus: status);
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin();

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings);

		// Assert
		result.Should().BeFalse(because: "the site refused the backup request");
		arrangement.Logger.Received(1).WriteError("Package installation failed: the backup was not confirmed - the "
			+ $"environment answered the backup request with HTTP {status} and no service response, so the package "
			+ "was not installed.");
		capture.Last.Should().BeEquivalentTo(new SiteResponse(status, null, null, SiteResponse.EmptyBody),
			because: "the failed install reports the site's answer to the backup");
	}

	[Test]
	[Description("A body that reports success under a failure status is not taken as a confirmed backup.")]
	public void Install_ShouldStop_WhenTheBackupReportsSuccessUnderAFailureStatus() {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller(installResponse: "{\"success\":true}",
			backupResponse: BackupCreated, backupStatus: 500);

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings);

		// Assert
		result.Should().BeFalse(because: "the status says the backup request failed");
		arrangement.Logger.Received(1).WriteError("Package installation failed: the backup was not confirmed - the "
			+ "environment answered the backup request with HTTP 500, although its body reports success, so the "
			+ "package was not installed.");
	}

	[Test]
	[Description("With the backup skipped, no backup request is sent and the installation runs, as before.")]
	public void Install_ShouldSendNoBackupRequest_WhenTheBackupIsSkipped() {
		// Arrange
		InstallerArrangement arrangement = ArrangeInstaller(installResponse: "{\"success\":true}",
			backupResponse: "{\"success\":false}");

		// Act
		bool result = arrangement.Installer.Install(arrangement.PackagePath, arrangement.EnvironmentSettings,
			createBackup: false);

		// Assert
		result.Should().BeTrue(because: "the installation succeeded and no backup was asked for");
		PostedUrls(arrangement.Session).Should().NotContain(url => url.Contains(BackupOperation),
			because: "a skipped backup is not requested");
		arrangement.Logger.Received(1).WriteInfo("Package backup skipped.");
	}

	private static bool IsInstallRequest(string url) =>
		url.EndsWith("/InstallPackage", StringComparison.Ordinal);

	// The URL of every POST the session sent, through either the string or the status-keeping method.
	private static IEnumerable<string> PostedUrls(object session) =>
		PostedRequests(session).Select(request => request.Url);

	private static IEnumerable<string> PostedBodies(object session, string urlPart) =>
		PostedRequests(session).Where(request => request.Url.Contains(urlPart, StringComparison.Ordinal))
			.Select(request => request.Body);

	private static IEnumerable<(string Url, string Body)> PostedRequests(object session) =>
		session.ReceivedCalls()
			.Select(call => (call.GetMethodInfo().Name, Arguments: call.GetArguments()))
			.Where(call => call.Name is nameof(IApplicationClient.ExecutePostRequest)
				or nameof(IStatusPreservingApplicationClient.SendKeepingStatus))
			.Select(call => call.Name == nameof(IApplicationClient.ExecutePostRequest)
				? ((string)call.Arguments[0], (string)call.Arguments[1])
				: ((string)call.Arguments[1], (string)call.Arguments[2]));

	private InstallerArrangement ArrangeInstaller(string installResponse, int? installStatus = null,
		string logAfterInstall = null, string backupResponse = BackupCreated, int? backupStatus = null,
		bool backupRedirected = false, string fallbackBackupResponse = BackupCreated, int? fallbackBackupStatus = null) {
		string packagePath = "T:\\Package.gz";
		FileSystem.AddFile(packagePath, new System.IO.Abstractions.TestingHelpers.MockFileData(new byte[0]));
		// The installer is built for one environment and installs into another, the way WorkspaceInstaller and
		// apply-environment-manifest use it, so a step that reads the constructor's settings is caught.
		EnvironmentSettings constructorSettings = new() { IsNetCore = true, Uri = "http://constructor-environment" };
		EnvironmentSettings environmentSettings = new() { IsNetCore = true, Uri = "http://install-environment" };
		// With a status, the session keeps it the way the real client does, so the answers are sent through
		// SendKeepingStatus; without one they come through the string POST as before. Each backup operation gets
		// its own answer, by default the one Creatio gives a backup it made.
		bool keepsStatus = installStatus is not null || backupStatus is not null || fallbackBackupStatus is not null;
		IOwnedApplicationClient session = keepsStatus
			? Substitute.For<IOwnedApplicationClient, IStatusPreservingApplicationClient>()
			: Substitute.For<IOwnedApplicationClient>();
		session.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>()).Returns(installResponse);
		session.ExecutePostRequest(Arg.Is<string>(url => url.EndsWith(FirstBackupOperation, StringComparison.Ordinal)), Arg.Any<string>(),
			Arg.Any<int>()).Returns(backupResponse);
		session.ExecutePostRequest(Arg.Is<string>(url => url.EndsWith(FallbackBackupOperation, StringComparison.Ordinal)), Arg.Any<string>(),
			Arg.Any<int>()).Returns(fallbackBackupResponse);
		if (keepsStatus) {
			IStatusPreservingApplicationClient keeping = (IStatusPreservingApplicationClient)session;
			keeping.SendKeepingStatus(default, default, default, default, default, default, default)
				.ReturnsForAnyArgs(new SiteHttpResponse(installStatus ?? 200, installResponse));
			keeping.SendKeepingStatus(Arg.Any<SiteRequestVerb>(),
					Arg.Is<string>(url => url.EndsWith(FirstBackupOperation, StringComparison.Ordinal)),
					Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<bool>())
				.Returns(new SiteHttpResponse(backupStatus ?? 200, backupResponse) { Redirected = backupRedirected });
			keeping.SendKeepingStatus(Arg.Any<SiteRequestVerb>(),
					Arg.Is<string>(url => url.EndsWith(FallbackBackupOperation, StringComparison.Ordinal)),
					Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<bool>())
				.Returns(new SiteHttpResponse(fallbackBackupStatus ?? 200, fallbackBackupResponse));
		}
		IApplicationClientFactory clientFactory = Substitute.For<IApplicationClientFactory>();
		clientFactory.CreateClient(Arg.Any<EnvironmentSettings>()).Returns(session);
		IApplicationLogProvider logProvider = Substitute.For<IApplicationLogProvider>();
		if (logAfterInstall is null) {
			logProvider.GetInstallationLog(Arg.Any<IApplicationClient>(), Arg.Any<EnvironmentSettings>())
				.Returns("baseline\r\n");
		}
		else {
			logProvider.GetInstallationLog(Arg.Any<IApplicationClient>(), Arg.Any<EnvironmentSettings>())
				.Returns("baseline\r\n", logAfterInstall);
		}
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(Arg.Any<string>(), Arg.Any<EnvironmentSettings>())
			.Returns(callInfo => callInfo.ArgAt<string>(0));
		IApplication application = Substitute.For<IApplication>();
		IDesignNodeSessionGuard guard = Substitute.For<IDesignNodeSessionGuard>();
		ILogger logger = Substitute.For<ILogger>();
		PackageInstaller installer = new(logProvider, constructorSettings, clientFactory, application,
			Substitute.For<IPackageArchiver>(), Substitute.For<ISqlScriptExecutor>(), serviceUrlBuilder,
			new FileSystem(FileSystem), logger, Substitute.For<IPackageLockManager>(), guard);
		return new InstallerArrangement(installer, environmentSettings, packagePath, session, clientFactory,
			logProvider, application, guard, logger);
	}

	private sealed record InstallerArrangement(PackageInstaller Installer, EnvironmentSettings EnvironmentSettings,
		string PackagePath, IOwnedApplicationClient Session, IApplicationClientFactory ClientFactory,
		IApplicationLogProvider LogProvider, IApplication Application, IDesignNodeSessionGuard Guard, ILogger Logger);
}
