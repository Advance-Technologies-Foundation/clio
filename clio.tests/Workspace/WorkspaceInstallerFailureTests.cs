using System;
using System.Linq;
using Clio.Common;
using Clio.Package;
using Clio.Tests.Command;
using Clio.Tests.Infrastructure;
using Clio.Utilities;
using Clio.Workspaces;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Workspace;

/// <summary>
/// A workspace installation the environment reports as failed fails the install, instead of being dropped.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Workspace")]
public sealed class WorkspaceInstallerFailureTests : BaseClioModuleTests {

	private static readonly string PackagesPath = TestFileSystem.GetRootedPath("ws-exit-code", "packages");

	private IPackageInstaller _packageInstaller;
	private IApplicationInstaller _applicationInstaller;
	private IOSPlatformChecker _osPlatformChecker;
	private IPackageBuilder _packageBuilder;
	private IStandalonePackageFileManager _standalonePackageFileManager;
	private ILogger _logger;

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		base.AdditionalRegistrations(containerBuilder);
		_packageInstaller = Substitute.For<IPackageInstaller>();
		_applicationInstaller = Substitute.For<IApplicationInstaller>();
		IApplicationClientFactory applicationClientFactory = Substitute.For<IApplicationClientFactory>();
		IWorkspacePathBuilder workspacePathBuilder = Substitute.For<IWorkspacePathBuilder>();
		workspacePathBuilder.PackagesFolderPath.Returns(PackagesPath);
		_osPlatformChecker = Substitute.For<IOSPlatformChecker>();
		_osPlatformChecker.IsWindowsEnvironment.Returns(true);
		_packageBuilder = Substitute.For<IPackageBuilder>();
		_standalonePackageFileManager = Substitute.For<IStandalonePackageFileManager>();
		_logger = Substitute.For<ILogger>();
		containerBuilder.AddSingleton(Substitute.For<IPackageArchiver>());
		containerBuilder.AddSingleton(_packageInstaller);
		containerBuilder.AddSingleton(_applicationInstaller);
		containerBuilder.AddSingleton(applicationClientFactory);
		containerBuilder.AddSingleton(workspacePathBuilder);
		containerBuilder.AddSingleton(_osPlatformChecker);
		containerBuilder.AddSingleton(_packageBuilder);
		containerBuilder.AddSingleton(_standalonePackageFileManager);
		containerBuilder.AddSingleton(_logger);
	}

	public override void TearDown() {
		_packageInstaller.ClearReceivedCalls();
		_applicationInstaller.ClearReceivedCalls();
		_packageBuilder.ClearReceivedCalls();
		_logger.ClearReceivedCalls();
		base.TearDown();
	}

	[Test]
	[Description("When the package installer answers false (it has logged \"Package installation failed: <reason>\"), Install throws and names the packages, so push-workspace cannot log Done and exit 0.")]
	public void Install_ShouldThrowAndNameThePackages_WhenThePackageInstallerReportsAFailure() {
		// Arrange
		_packageInstaller.Install(Arg.Any<string>(), Arg.Any<EnvironmentSettings>(), Arg.Any<PackageInstallOptions>(),
			Arg.Any<string>(), Arg.Any<bool>()).Returns(false);
		IWorkspaceInstaller sut = Container.GetRequiredService<IWorkspaceInstaller>();

		// Act
		Action act = () => sut.Install(["UsrA", "UsrB"]);

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "the environment reported the installation as failed")
			.WithMessage("Workspace packages may not have been installed: UsrA, UsrB.",
				because: "the closing error names what was not installed; the installer has already logged why");
	}

	[Test]
	[Description("When the application installer answers false, Install throws and does not log 'Installation completed successfully.' first.")]
	public void Install_ShouldThrowWithoutClaimingSuccess_WhenTheApplicationInstallerReportsAFailure() {
		// Arrange
		_applicationInstaller.Install(Arg.Any<string>(), Arg.Any<EnvironmentSettings>(), Arg.Any<string>(),
			Arg.Any<bool?>(), Arg.Any<bool>()).Returns(false);
		IWorkspaceInstaller sut = Container.GetRequiredService<IWorkspaceInstaller>();

		// Act
		Action act = () => sut.Install(["UsrA"], useApplicationInstaller: true);

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "the environment reported the installation as failed");
		_logger.DidNotReceive().WriteInfo("Installation completed successfully.");
	}

	[Test]
	[Description("A failure for many packages names the first ten and counts the rest, so the closing line stays short.")]
	public void Install_ShouldNameTenPackagesAndCountTheRest_WhenManyPackagesWereNotInstalled() {
		// Arrange
		_packageInstaller.Install(Arg.Any<string>(), Arg.Any<EnvironmentSettings>(), Arg.Any<PackageInstallOptions>(),
			Arg.Any<string>(), Arg.Any<bool>()).Returns(false);
		IWorkspaceInstaller sut = Container.GetRequiredService<IWorkspaceInstaller>();
		string[] packages = [.. Enumerable.Range(1, 12).Select(index => $"UsrPkg{index}")];

		// Act
		Action act = () => sut.Install(packages);

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "the environment reported the installation as failed")
			.WithMessage("*UsrPkg10 and 2 more.", because: "the eleventh and twelfth packages are counted, not listed");
	}

	[Test]
	[Description("A successful installation still completes without an error, and the application-installer path still confirms it.")]
	public void Install_ShouldComplete_WhenTheInstallerReportsSuccess() {
		// Arrange
		_applicationInstaller.Install(Arg.Any<string>(), Arg.Any<EnvironmentSettings>(), Arg.Any<string>(),
			Arg.Any<bool?>(), Arg.Any<bool>()).Returns(true);
		IWorkspaceInstaller sut = Container.GetRequiredService<IWorkspaceInstaller>();

		// Act
		Action act = () => sut.Install(["UsrA"], useApplicationInstaller: true);

		// Assert
		act.Should().NotThrow(because: "the installer reported success");
		_logger.Received(1).WriteInfo("Installation completed successfully.");
	}

	[Test]
	[Description("Standalone packages are built for a .NET Framework environment from a non-Windows host without wait options: the overload with them fails on an unchanged package, which would break a repeated push-workspace.")]
	public void Install_ShouldBuildStandalonePackagesWithoutWaitOptions_WhenHostIsNotWindows() {
		// Arrange
		_osPlatformChecker.IsWindowsEnvironment.Returns(false);
		_standalonePackageFileManager.FindStandalonePackagesNames(PackagesPath).Returns(["UsrStandalone"]);
		_applicationInstaller.Install(Arg.Any<string>(), Arg.Any<EnvironmentSettings>(), Arg.Any<string>(),
			Arg.Any<bool?>(), Arg.Any<bool>()).Returns(true);
		IWorkspaceInstaller sut = Container.GetRequiredService<IWorkspaceInstaller>();

		// Act
		Action act = () => sut.Install(["UsrStandalone"], useApplicationInstaller: true);

		// Assert
		act.Should().NotThrow(because: "the installer reported success and an unchanged package is not a failure");
		_packageBuilder.Received(1).Build(Arg.Is<System.Collections.Generic.IEnumerable<string>>(names => names.Single() == "UsrStandalone"));
		_packageBuilder.DidNotReceiveWithAnyArgs().Build(default, default);
	}
}
