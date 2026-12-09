using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Common;

/// <summary>
/// Proves a file download carries clio's own deadline instead of the NuGet client's 100-second default.
/// </summary>
/// <remarks>
/// The NuGet client's deadline covers the site preparing the archive and every body read. Left at its default,
/// dconf's CoreBin and Lib downloads from a real site were cancelled after 100 seconds with "The operation was
/// canceled.", and the workspace got no CoreBin.
/// </remarks>
[TestFixture]
[Category("Unit")]
[Property("Module", "Common")]
internal sealed class CreatioClientAdapterDownloadDeadlineTests {

	private const int NuGetDefaultTimeoutMilliseconds = 100_000;

	// Its own scoreboard, never the process-wide one: a test that reached the shared singleton would be
	// order-dependent under parallel execution.
	private static CreatioClientAdapter CreateAdapter(ICreatioClientTransport transport) =>
		new(transport, reauthExecutor: null,
			new LoginDiagnostics(new LoginDiagnostics.LoginAttemptScoreboard()));

	[Test]
	[Description("DownloadFile hands the transport clio's file download deadline, not the NuGet default")]
	public void DownloadFile_ShouldPassTheFileDownloadDeadline_WhenInvoked() {
		// Arrange
		ICreatioClientTransport transport = Substitute.For<ICreatioClientTransport>();
		CreatioClientAdapter adapter = CreateAdapter(transport);

		// Act
		adapter.DownloadFile("https://host/rest/CreatioApiGateway/GetCoreBinFolder", "/tmp/CoreBin.zip", "{}");

		// Assert
		transport.Received(1).DownloadFile("https://host/rest/CreatioApiGateway/GetCoreBinFolder",
			"/tmp/CoreBin.zip", "{}", CreatioClientAdapter.FileDownloadTimeoutMilliseconds);
	}

	[Test]
	[Description("The file download deadline is longer than the NuGet default yet finite, so a stalled site still ends")]
	public void FileDownloadTimeout_ShouldBeLongerThanTheNuGetDefaultAndFinite() {
		// Assert
		CreatioClientAdapter.FileDownloadTimeoutMilliseconds.Should().BeGreaterThan(NuGetDefaultTimeoutMilliseconds,
			because: "the 100-second default cancelled real CoreBin and Lib downloads");
		CreatioClientAdapter.FileDownloadTimeoutMilliseconds.Should().BePositive(
			because: "an MCP host is not guaranteed to cancel a stalled call, so the download needs a finite bound");
	}
}
