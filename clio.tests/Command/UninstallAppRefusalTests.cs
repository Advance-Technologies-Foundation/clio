using System;
using ATF.Repository.Providers;
using Clio.Command;
using Clio.Command.PackageCommand;
using Clio.Common;
using Clio.Package;
using Clio.UserEnvironment;
using Clio.WebApplication;
using CreatioModel;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Category("Unit")]
public sealed class UninstallAppRefusalTests {

	private const string Refusal =
		"{\"success\":false,\"errorInfo\":{\"errorCode\":\"AppUninstallError\",\"message\":\"Application is used by another application\"}}";

	private static (UninstallAppCommand Command, IApplicationClient Client, ILogger Logger) Build(string answer) {
		IApplicationClient client = Substitute.For<IApplicationClient>();
		client.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(answer);
		ILogger logger = Substitute.For<ILogger>();
		UninstallAppCommand command = new(client, new EnvironmentSettings { Uri = "http://sandbox" },
			Substitute.For<IDataProvider>(),
			new ApplicationManager(Substitute.For<IWorkingDirectoriesProvider>(), Substitute.For<IDataProvider>(),
				Substitute.For<ISettingsRepository>(), Substitute.For<IApplicationClientFactory>(),
				Substitute.For<IApplicationInstaller>())) { Logger = logger };
		return (command, client, logger);
	}

	[Test]
	[Description("A refused uninstall (HTTP 200, success:false) exits 1, names the server's reason and never prints Done.")]
	public void Execute_Should_Fail_When_UninstallApp_Answers_SuccessFalse() {
		// Arrange
		(UninstallAppCommand command, _, ILogger logger) = Build(Refusal);

		// Act
		int exitCode = command.Execute(new UninstallAppOptions { Name = Guid.NewGuid().ToString() });

		// Assert
		exitCode.Should().Be(1, because: "Creatio refused the uninstall, so the application is still installed");
		logger.Received(1).WriteError(Arg.Is<string>(text =>
			text.Contains("refused to uninstall", StringComparison.Ordinal)
			&& text.Contains("Application is used by another application", StringComparison.Ordinal)));
		logger.DidNotReceive().WriteInfo(Arg.Is<string>(text => text.StartsWith("Done", StringComparison.Ordinal)));
	}

	[Test]
	[Description("A detail-less success:false is still a refusal.")]
	public void Execute_Should_Fail_When_UninstallApp_Answers_Bare_SuccessFalse() {
		(UninstallAppCommand command, _, _) = Build("{\"success\":false}");
		command.Execute(new UninstallAppOptions { Name = Guid.NewGuid().ToString() }).Should().Be(1);
	}

	[TestCase("{\"success\":true}")]
	[TestCase("{\"success\":true,\"errorInfo\":null}")]
	[TestCase("")]
	[Description("A successful answer (or an empty body, which carries no refusal) still exits 0 with Done.")]
	public void Execute_Should_Succeed_When_UninstallApp_Answers_Success(string answer) {
		(UninstallAppCommand command, _, ILogger logger) = Build(answer);
		command.Execute(new UninstallAppOptions { Name = Guid.NewGuid().ToString() }).Should().Be(0);
		logger.DidNotReceive().WriteError(Arg.Any<string>());
	}

	[Test]
	[Description("An HTML error page in place of JSON is a refusal, not a success.")]
	public void Execute_Should_Fail_When_UninstallApp_Answers_An_Error_Page() {
		(UninstallAppCommand command, _, _) = Build(
			"<!DOCTYPE html><html><head><title>500 - Internal server error.</title></head><body></body></html>");
		command.Execute(new UninstallAppOptions { Name = Guid.NewGuid().ToString() }).Should().Be(1);
	}

	[TestCase(Refusal, false)]
	[TestCase("{\"success\":false}", false)]
	[TestCase("{\"success\":true}", true)]
	[Description("ApplicationInstaller.UnInstall (apply-manifest) returns false on a refusal, so the manifest run records the failure.")]
	public void Installer_UnInstall_Should_Return_False_When_The_Environment_Refuses(string answer, bool expected) {
		// Arrange
		IApplicationClientFactory factory = Substitute.For<IApplicationClientFactory>();
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>()).Returns(answer);
		factory.CreateOwnedClient(Arg.Any<EnvironmentSettings>()).Returns(client);
		IServiceUrlBuilder urls = Substitute.For<IServiceUrlBuilder>();
		urls.Build(Arg.Any<string>(), Arg.Any<EnvironmentSettings>()).Returns(call => call.ArgAt<string>(0));
		ILogger logger = Substitute.For<ILogger>();
		ApplicationInstaller installer = new(Substitute.For<IApplicationLogProvider>(), new EnvironmentSettings(),
			factory, Substitute.For<IApplication>(), Substitute.For<IPackageArchiver>(),
			Substitute.For<ISqlScriptExecutor>(), urls, Substitute.For<Clio.Common.IFileSystem>(), logger,
			Substitute.For<IPackageLockManager>(), Substitute.For<IDesignNodeSessionGuard>());

		// Act
		bool result = installer.UnInstall(new SysInstalledApp { Code = "UsrHrDocument" },
			new EnvironmentSettings { Uri = "http://sandbox" });

		// Assert
		result.Should().Be(expected);
	}
}
