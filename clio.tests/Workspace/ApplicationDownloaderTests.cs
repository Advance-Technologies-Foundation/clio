using System;
using System.Collections.Generic;
using System.Linq;
using Clio.Common;
using Clio.Common.CsProjManager;
using Clio.Tests.Command;
using Clio.Tests.Extensions;
using Clio.WebApplication;
using Clio.Workspaces;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ClearExtensions;
using NUnit.Framework;

namespace Clio.Tests.Workspace;

[TestFixture(Category = "Unit")]
[Property("Module", "Workspace")]
public class ApplicationDownloaderTests : BaseClioModuleTests
{

	#region Fields: Private

	private readonly IDownloader _downloaderMock = Substitute.For<IDownloader>();
	private readonly IInitializedCsprojFile _initializedCsprojFile = Substitute.For<IInitializedCsprojFile>();
	private readonly ICsprojFile _csprojFileMock = Substitute.For<ICsprojFile>();
	private readonly IClioGateway _clioGatewayMock = Substitute.For<IClioGateway>();
	private readonly ILogger _loggerMock = Substitute.For<ILogger>();

	private readonly Func<string, string> _mockHintPath = packageName => "$(RelativePkgFolderPath)/"
		+ packageName +
		"/$(StandalonePackageAssemblyPath)/"
		+ packageName + ".dll";

	#endregion

	#region Methods: Protected

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder){
		containerBuilder.AddSingleton(_csprojFileMock);
		containerBuilder.AddSingleton(_downloaderMock);
		containerBuilder.AddSingleton(_clioGatewayMock);
		containerBuilder.AddSingleton(_loggerMock);
	}

	#endregion

	public override void Setup() {
		base.Setup();
		FileSystem.AddDirectory("C:\\CalendarBase\\Schemas");
	}

	[Test]
	public void Download_Should_DownloadFiles(){
		// Arrange
		_csprojFileMock.Initialize(Arg.Any<string>()).Returns(_initializedCsprojFile);
		IApplicationDownloader downloader = Container.GetRequiredService<IApplicationDownloader>();
		List<Reference> refs = [
			new("CalendarBase", null, _mockHintPath("CalendarBase"), false, false)
		];
		_initializedCsprojFile.GetPackageReferences()
			.Returns(refs);
		IServiceUrlBuilder serviceUrlBuilder = Container.GetRequiredService<IServiceUrlBuilder>();
		_clioGatewayMock.IsCompatibleWith("2.0.0.29").Returns(true);
		_clioGatewayMock.IsCompatibleWith("2.0.0.0").Returns(true);
		
		// Act
		downloader.Download(["CalendarBase"]);

		// Assert
		_downloaderMock
			.Received(1)
			.DownloadPackageDll(Arg.Is<IEnumerable<DownloadInfo>>(d =>
				EvalDownloadInfo(d.First(),"CalendarBase", serviceUrlBuilder)));
		_downloaderMock.ClearReceivedCalls();
	}
	
	[Test]
	public void DownloadPackageDll_Skips_When_ClioGateIsOld(){
		// Arrange
		_csprojFileMock.Initialize(Arg.Any<string>()).Returns(_initializedCsprojFile);
		IApplicationDownloader downloader = Container.GetRequiredService<IApplicationDownloader>();
		List<Reference> refs = [
			new("CalendarBase", null, _mockHintPath("CalendarBase"), false, false)
		];
		_initializedCsprojFile.GetPackageReferences().Returns(refs);
		IServiceUrlBuilder serviceUrlBuilder = Container.GetRequiredService<IServiceUrlBuilder>();
		_clioGatewayMock.IsCompatibleWith("2.0.0.29").Returns(false);
		
		// Act
		downloader.Download(["CalendarBase"]);

		// Assert
		_downloaderMock
			.Received(0)
			.DownloadPackageDll(Arg.Is<IEnumerable<DownloadInfo>>(d =>
				EvalDownloadInfo(d.First(),"CalendarBase", serviceUrlBuilder)));
		
		_downloaderMock.ClearReceivedCalls();
	}
	
	[Test]
	[Description("Without cliogate the core-library download is skipped with a warning that names install-gate and the site restart, so an agent offers the install and asks first (APD-21218).")]
	public void Download_Should_Warn_With_InstallGate_Hint_When_ClioGate_Is_Missing(){
		// Arrange
		IApplicationDownloader downloader = Container.GetRequiredService<IApplicationDownloader>();
		_clioGatewayMock.IsCompatibleWith("2.0.0.0").Returns(false);
		List<string> warnings = CaptureWarnings();
		bool downloaded = false;
		_downloaderMock.When(d => d.Download(Arg.Any<IEnumerable<DownloadInfo>>())).Do(_ => downloaded = true);

		// Act
		downloader.Download(["CalendarBase"]);

		// Assert
		warnings.Should().ContainSingle(message => message.Contains(ClioGateInstallHint.Text),
			because: "the agent reads this warning and must learn to offer install-gate and ask before the restart");
		downloaded.Should().BeFalse(because: "without cliogate the core libraries cannot be downloaded");
	}

	[Test]
	[Description("With a cliogate too old for package dlls the dll download is skipped with a warning that names install-gate and the site restart (APD-21218).")]
	public void DownloadPackageDll_Should_Warn_With_InstallGate_Hint_When_ClioGate_Is_Old(){
		// Arrange
		_csprojFileMock.Initialize(Arg.Any<string>()).Returns(_initializedCsprojFile);
		_initializedCsprojFile.GetPackageReferences().Returns([
			new Reference("CalendarBase", null, _mockHintPath("CalendarBase"), false, false)
		]);
		IApplicationDownloader downloader = Container.GetRequiredService<IApplicationDownloader>();
		_clioGatewayMock.IsCompatibleWith("2.0.0.0").Returns(true);
		_clioGatewayMock.IsCompatibleWith("2.0.0.29").Returns(false);
		List<string> warnings = CaptureWarnings();
		bool dllsDownloaded = false;
		_downloaderMock.When(d => d.DownloadPackageDll(Arg.Any<IEnumerable<DownloadInfo>>())).Do(_ => dllsDownloaded = true);

		// Act
		downloader.Download(["CalendarBase"]);

		// Assert
		warnings.Should().ContainSingle(message =>
			message.Contains("package dlls") && message.Contains(ClioGateInstallHint.Text),
			because: "the skipped dll download must lead the agent to offer install-gate and ask first");
		dllsDownloaded.Should().BeFalse(because: "a cliogate older than 2.0.0.29 cannot serve package dlls");
	}

	[Test]
	[Description("Without cliogate the Autogenerated folders are skipped with a warning that names install-gate and the site restart, instead of failing the restore with a bare 404 after the packages are already on disk (APD-21218).")]
	public void DownloadAutogeneratedPackages_ShouldWarnAndSkip_WhenClioGateIsMissing(){
		// Arrange
		IApplicationDownloader downloader = Container.GetRequiredService<IApplicationDownloader>();
		_clioGatewayMock.IsCompatibleWith(Arg.Any<string>()).Returns(false);
		List<string> warnings = CaptureWarnings();

		// Act
		downloader.DownloadAutogeneratedPackages(["CalendarBase"]);

		// Assert
		_downloaderMock.ReceivedCalls().Should().BeEmpty(
			because: "a site without cliogate answers 404 to every request for these folders");
		warnings.Should().ContainSingle(message => message.Contains("Autogenerated") && message.Contains(ClioGateInstallHint.Text),
			because: "the skipped folders must lead the agent to offer install-gate and ask before the restart");
	}

	[Test]
	[Description("When the cliogate check itself fails, for example because the account may not read SysPackage, the Autogenerated folders are still downloaded as they were before the check, and a warning says so and names the command that shows the reason. A failed check must not break a restore on a site that has cliogate (APD-21218).")]
	public void DownloadAutogeneratedPackages_ShouldStillDownload_WhenClioGateCheckFails(){
		// Arrange
		IApplicationDownloader downloader = Container.GetRequiredService<IApplicationDownloader>();
		_clioGatewayMock.IsCompatibleWith(Arg.Any<string>())
			.Returns(_ => throw new InvalidOperationException("SelectQuery failed: access denied"));
		List<string> warnings = CaptureWarnings();

		// Act
		downloader.DownloadAutogeneratedPackages(["CalendarBase"]);

		// Assert
		_downloaderMock.Received(1).Download(Arg.Any<IEnumerable<DownloadInfo>>());
		warnings.Should().ContainSingle(message => message.Contains(nameof(InvalidOperationException)) && message.Contains("clio list-packages") && message.Contains(ClioGateInstallHint.Text),
			because: "if the download then fails too, the user needs a way to the reason, and the remedy");
	}

	[Test]
	[Description("With cliogate the Autogenerated folder of each package is downloaded and nothing is warned (APD-21218).")]
	public void DownloadAutogeneratedPackages_ShouldDownloadTheFolders_WhenClioGateIsInstalled(){
		// Arrange
		IApplicationDownloader downloader = Container.GetRequiredService<IApplicationDownloader>();
		_clioGatewayMock.IsCompatibleWith("2.0.0.0").Returns(true);
		List<string> warnings = CaptureWarnings();
		List<string> downloadedArchives = [];
		_downloaderMock.When(d => d.Download(Arg.Any<IEnumerable<DownloadInfo>>()))
			.Do(call => downloadedArchives.AddRange(call.Arg<IEnumerable<DownloadInfo>>().Select(info => info.ArchiveName)));

		// Act
		downloader.DownloadAutogeneratedPackages(["CalendarBase"]);

		// Assert
		downloadedArchives.Should().Equal(["Autogenerated.CalendarBase"],
			because: "cliogate serves the folder, so it is requested");
		warnings.Should().BeEmpty(
			because: "a site with cliogate needs no install offer");
	}

	private List<string> CaptureWarnings(){
		List<string> warnings = [];
		_loggerMock.When(logger => logger.WriteWarning(Arg.Any<string>())).Do(call => warnings.Add(call.Arg<string>()));
		return warnings;
	}

	[TearDown]
	public void ClearSubstitutes(){
		_loggerMock.ClearReceivedCalls();
		_clioGatewayMock.ClearSubstitute(ClearOptions.All);
		_downloaderMock.ClearReceivedCalls();
	}

	[Test]
	public void Download_Skips_WhenPackagesEmpty(){
		// Arrange
		_csprojFileMock.Initialize(Arg.Any<string>()).Returns(_initializedCsprojFile);
		IApplicationDownloader downloader = Container.GetRequiredService<IApplicationDownloader>();
		_initializedCsprojFile.GetPackageReferences().Returns([]);
		_clioGatewayMock.IsCompatibleWith("2.0.0.29").Returns(true);
		
		// Act
		downloader.Download(Array.Empty<string>());

		// Assert
		_downloaderMock
			.Received(0)
			.DownloadPackageDll(Arg.Any<IEnumerable<DownloadInfo>>());
		_downloaderMock.ClearReceivedCalls();
	}
	
	
	
	
	private static bool EvalDownloadInfo(DownloadInfo downloadInfo, string packageName, IServiceUrlBuilder serviceUrlBuilder){
		bool t1 = downloadInfo.Url == serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.DownloadPackageDllFile);
		bool t2 = $"{packageName}.dll" == downloadInfo.ArchiveName;
		return t1 && t2;
	}

}
