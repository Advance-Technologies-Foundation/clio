using System.Threading;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Common;

/// <summary>
/// Proves a file download carries clio's own deadline instead of the NuGet client's 100-second default.
/// </summary>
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
	[Description("DownloadFile hands the transport clio's file download deadline: longer than the NuGet default that cancelled real CoreBin downloads, and finite")]
	public void DownloadFile_ShouldPassTheFileDownloadDeadline_WhenInvoked() {
		// Arrange
		ICreatioClientTransport transport = Substitute.For<ICreatioClientTransport>();
		int? passed = null;
		transport.When(t => t.DownloadFile(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>()))
			.Do(call => passed = call.ArgAt<int>(3));
		CreatioClientAdapter adapter = CreateAdapter(transport);

		// Act
		adapter.DownloadFile("https://host/rest/CreatioApiGateway/GetCoreBinFolder", "/tmp/CoreBin.zip", "{}");

		// Assert
		passed.Should().Be(CreatioClientAdapter.FileDownloadTimeoutMilliseconds,
			because: "the adapter must pass its own deadline, or the NuGet client applies its 100-second default");
		passed.Should().BeGreaterThan(NuGetDefaultTimeoutMilliseconds,
			because: "the 100-second default cancelled real CoreBin and Lib downloads");
		passed.Should().NotBe(Timeout.Infinite,
			because: "the download takes no cancellation token, so only the deadline ends a stalled transfer");
	}
}
