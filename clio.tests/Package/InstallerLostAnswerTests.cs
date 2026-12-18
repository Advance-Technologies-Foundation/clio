using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Clio.Common;
using Clio.Package;
using Clio.Requests;
using Clio.Tests.Command;
using Clio.WebApplication;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;
using FileSystem = Clio.Common.FileSystem;

namespace Clio.Tests.Package;

/// <summary>
/// GH-2122: what both installers report when the site installed, or may still be installing, but its answer was lost,
/// and what they do with an error page that comes back instead of the installation log. The log is read through the
/// real <see cref="ApplicationLogProvider"/>, so the cases cover the path a site's answer takes.
/// </summary>
// [NonParallelizable]: the installers read the process-wide GlobalContext.FailOnError during Install().
[TestFixture(false)]
[TestFixture(true)]
[Category("Unit")]
[Property("Module", "Package")]
[NonParallelizable]
internal sealed class InstallerLostAnswerTests(bool useApplicationInstaller) : BaseClioModuleTests {

	private const string Baseline = "Package \"UsrEarlier\" was installed\r\n";
	private const string StartedLines = "Starting package installation\r\nInstalling UsrLost\r\n";
	private const string FinishedLines = "Configuration build finished\r\nPackage installation finished\r\n";

	// Longer than the lines this run adds, so counting its length would hide all of them.
	private static readonly string ErrorPage = "<!DOCTYPE html><html><head><style>body{font-family:\"Verdana\"}</style></head>"
		+ "<body><H1>500 - Internal Server Error</H1>" + new string('x', 500) + "</body></html>";

	private bool _originalFailOnError;
	private ILogger _logger;
	private IOwnedApplicationClient _session;
	private IApplication _application;
	private IPackageLockManager _lockManager;
	private EnvironmentSettings _settings;

	public override void Setup() {
		base.Setup();
		_originalFailOnError = GlobalContext.FailOnError;
		GlobalContext.FailOnError = false;
		_logger = Substitute.For<ILogger>();
		_application = Substitute.For<IApplication>();
		_lockManager = Substitute.For<IPackageLockManager>();
		_session = Substitute.For<IOwnedApplicationClient>();
		_settings = new EnvironmentSettings { IsNetCore = true, DeveloperModeEnabled = true, Uri = "http://site" };
	}

	public override void TearDown() {
		GlobalContext.FailOnError = _originalFailOnError;
		_session?.Dispose();
		base.TearDown();
	}

	// The log reads of one run in order: before the installation, while it runs, after it. The installation request is
	// answered only after the second read was served, so each read takes its own place without any waiting.
	private bool Install(Func<string> installAnswer, string before, string during, string after, string reportPath = null) {
		const string packagePath = "T:\\UsrLost.gz";
		FileSystem.AddFile(packagePath, new System.IO.Abstractions.TestingHelpers.MockFileData(Array.Empty<byte>()));
		using ManualResetEventSlim listenerHasRead = new();
		int reads = 0;
		_session.ExecuteGetRequest(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>()).Returns(_ => {
			int read = Interlocked.Increment(ref reads);
			if (read == 2) {
				listenerHasRead.Set();
			}
			return read switch { 1 => before, 2 => during, _ => after };
		});
		_session.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(call => {
				if (call.ArgAt<string>(0).Contains("Backup", StringComparison.Ordinal)) {
					return "{\"success\":true}";
				}
				if (!listenerHasRead.Wait(TimeSpan.FromSeconds(30))) {
					throw new InvalidOperationException("The log was not read while the installation ran.");
				}
				return installAnswer();
			});
		IApplicationClientFactory clientFactory = Substitute.For<IApplicationClientFactory>();
		clientFactory.CreateClient(Arg.Any<EnvironmentSettings>()).Returns(_session);
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(Arg.Any<string>(), Arg.Any<EnvironmentSettings>()).Returns(call => call.ArgAt<string>(0));
		ApplicationLogProvider logProvider = new(urlBuilder);
		IPackageArchiver archiver = Substitute.For<IPackageArchiver>();
		ISqlScriptExecutor sqlExecutor = Substitute.For<ISqlScriptExecutor>();
		IDesignNodeSessionGuard guard = Substitute.For<IDesignNodeSessionGuard>();
		FileSystem fileSystem = new(FileSystem);
		return useApplicationInstaller
			? new ApplicationInstaller(logProvider, _settings, clientFactory, _application, archiver, sqlExecutor,
				urlBuilder, fileSystem, _logger, _lockManager, guard).Install(packagePath, _settings, reportPath)
			: new PackageInstaller(logProvider, _settings, clientFactory, _application, archiver, sqlExecutor,
				urlBuilder, fileSystem, _logger, _lockManager, guard).Install(packagePath, _settings,
				reportPath: reportPath);
	}

	// The same installation through a client that keeps the status, the way the real one does: the log reads (GET) and
	// the installation request (POST) answer with a status.
	private bool InstallKeepingStatus(SiteHttpResponse installAnswer, params SiteHttpResponse[] logReads) {
		const string packagePath = "T:\\UsrLost.gz";
		FileSystem.AddFile(packagePath, new System.IO.Abstractions.TestingHelpers.MockFileData(Array.Empty<byte>()));
		_session = Substitute.For<IOwnedApplicationClient, IStatusPreservingApplicationClient>();
		using ManualResetEventSlim listenerHasRead = new();
		int reads = 0;
		((IStatusPreservingApplicationClient)_session).SendKeepingStatus(default, default, default, default, default,
				default, default)
			.ReturnsForAnyArgs(call => {
				if (call.ArgAt<SiteRequestVerb>(0) == SiteRequestVerb.Get) {
					int read = Interlocked.Increment(ref reads);
					if (read == 2) {
						listenerHasRead.Set();
					}
					return logReads[Math.Min(read, logReads.Length) - 1];
				}
				if (call.ArgAt<string>(1).Contains("Backup", StringComparison.Ordinal)) {
					return new SiteHttpResponse(200, "{\"success\":true}");
				}
				if (!listenerHasRead.Wait(TimeSpan.FromSeconds(30))) {
					throw new InvalidOperationException("The log was not read while the installation ran.");
				}
				return installAnswer;
			});
		IApplicationClientFactory clientFactory = Substitute.For<IApplicationClientFactory>();
		clientFactory.CreateClient(Arg.Any<EnvironmentSettings>()).Returns(_session);
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(Arg.Any<string>(), Arg.Any<EnvironmentSettings>()).Returns(call => call.ArgAt<string>(0));
		ApplicationLogProvider logProvider = new(urlBuilder);
		IPackageArchiver archiver = Substitute.For<IPackageArchiver>();
		ISqlScriptExecutor sqlExecutor = Substitute.For<ISqlScriptExecutor>();
		IDesignNodeSessionGuard guard = Substitute.For<IDesignNodeSessionGuard>();
		FileSystem fileSystem = new(FileSystem);
		return useApplicationInstaller
			? new ApplicationInstaller(logProvider, _settings, clientFactory, _application, archiver, sqlExecutor,
				urlBuilder, fileSystem, _logger, _lockManager, guard).Install(packagePath, _settings)
			: new PackageInstaller(logProvider, _settings, clientFactory, _application, archiver, sqlExecutor,
				urlBuilder, fileSystem, _logger, _lockManager, guard).Install(packagePath, _settings);
	}

	private static SiteHttpResponse Log(string body) => new(200, body);

	private static Func<string> Breaks(Exception failure) => () => throw failure;

	private string PrintedLog => string.Concat(Logged(nameof(ILogger.Write)));

	private IEnumerable<string> Logged(string method) => _logger.ReceivedCalls()
		.Where(call => call.GetMethodInfo().Name == method)
		.Select(call => call.GetArguments()[0] as string);

	private static IEnumerable<TestCaseData> LostAnswers() {
		// Creatio's client runs the request through Task.Result, so the fault arrives wrapped.
		yield return new TestCaseData(new AggregateException(
			new HttpRequestException("An error occurred while sending the request.", new IOException("reset by peer"))),
			"An error occurred while sending the request.").SetArgDisplayNames("broken connection, wrapped");
		yield return new TestCaseData(new HttpRequestException("connection closed"), "connection closed")
			.SetArgDisplayNames("broken connection");
		yield return new TestCaseData(new AggregateException(new TaskCanceledException("A task was canceled.")),
			"A task was canceled.").SetArgDisplayNames("timeout");
	}

	[TestCaseSource(nameof(LostAnswers))]
	[Description("An installation request that broke off without an answer is reported as not confirmed, never as a plain failure or a success, and nothing more is sent to a site that may still be installing.")]
	public void Install_ShouldReportNotConfirmed_WhenTheConnectionBreaks(Exception failure, string reason) {
		// Act
		bool result = Install(Breaks(failure), Baseline, Baseline + StartedLines, Baseline + StartedLines);

		// Assert
		result.Should().BeFalse(because: "nothing proves that the package was installed");
		Logged(nameof(ILogger.WriteError)).Should().ContainSingle(because: "the failure is reported once")
			.Which.Should().StartWith("Package installation failed: not confirmed", because: "a 5xx is reported the same way")
			.And.Contain(reason, because: "the operator needs the fault itself")
			.And.NotContain("One or more errors occurred", because: "the wrapper says nothing")
			.And.Contain("may still be running", because: "the site may go on with the installation")
			.And.Contain("does not show the end of an installation yet", because: "that is what the log says")
			.And.Contain("before installing again", because: "a second installation could overlap the first one");
		PrintedLog.Should().Be(StartedLines, because: "the log is printed up to the last line read");
		_application.DidNotReceiveWithAnyArgs().Restart(default, default);
		_lockManager.ReceivedCalls().Should().BeEmpty(because: "packages are not unlocked while the site may still install");
	}

	[Test]
	[Description("A finished installation in the log is a hint, not proof: the result stays a failure, and the message says what the log shows.")]
	public void Install_ShouldStayNotConfirmed_WhenTheLogShowsAFinishedInstallation() {
		// Act
		bool result = Install(Breaks(new HttpRequestException("connection closed")), Baseline,
			Baseline + StartedLines, Baseline + StartedLines + FinishedLines);

		// Assert
		result.Should().BeFalse(because: "everyone who installs on the site writes to the same log");
		Logged(nameof(ILogger.WriteError)).Should().ContainSingle()
			.Which.Should().Contain("shows that an installation finished after this one started").And.Contain("not proof");
		PrintedLog.Should().Be(StartedLines + FinishedLines, because: "the log is read once more after the break");
	}

	[Test]
	[Description("A finish line from before this installation is not taken for its end.")]
	public void Install_ShouldNotCountAnEarlierFinish_WhenTheConnectionBreaks() {
		// Act
		Install(Breaks(new HttpRequestException("connection closed")), FinishedLines, FinishedLines, FinishedLines);

		// Assert
		Logged(nameof(ILogger.WriteError)).Should().ContainSingle()
			.Which.Should().Contain("does not show the end of an installation yet");
	}

	[TestCase(502, "")]
	[TestCase(504, "")]
	[TestCase(502, "{\"Message\":\"An error has occurred.\"}")]
	[Description("GH-2122 review: a gateway's 5xx without a verdict - an empty body or its own JSON - can come while the installation still runs, so nothing more is sent, as with no answer at all.")]
	public void Install_ShouldSendNothingMore_WhenA5xxAnswersWithoutAVerdict(int status, string body) {
		// Act
		bool result = InstallKeepingStatus(new SiteHttpResponse(status, body), Log(Baseline),
			Log(Baseline + StartedLines), Log(Baseline + StartedLines));

		// Assert
		result.Should().BeFalse(because: "nothing proves that the package was installed");
		Logged(nameof(ILogger.WriteError)).Should().ContainSingle()
			.Which.Should().StartWith("Package installation failed: not confirmed");
		_application.DidNotReceiveWithAnyArgs().Restart(default, default);
		_lockManager.ReceivedCalls().Should().BeEmpty(because: "packages are not unlocked while the site may still install");
	}

	private static IEnumerable<TestCaseData> ErrorAnswersToTheLogRead() {
		yield return new TestCaseData(new SiteHttpResponse(502, "upstream request timeout")).SetArgDisplayNames("plain text");
		yield return new TestCaseData(new SiteHttpResponse(500, "{\"Message\":\"An error has occurred.\"}")).SetArgDisplayNames("JSON");
		yield return new TestCaseData(new SiteHttpResponse(504, ErrorPage)).SetArgDisplayNames("HTML page");
	}

	[TestCaseSource(nameof(ErrorAnswersToTheLogRead))]
	[Description("GH-2122 review: any error answer to a log read is no log, whatever its body, so no line of the real log is skipped.")]
	public void Install_ShouldSkipAnErrorAnswer_WhenItComesBetweenTwoLogReads(SiteHttpResponse error) {
		// Act
		bool result = InstallKeepingStatus(new SiteHttpResponse(200, "{\"success\":true}"), Log(Baseline), error,
			Log(Baseline + StartedLines + FinishedLines));

		// Assert
		result.Should().BeTrue(because: "the service confirmed the installation");
		PrintedLog.Should().Be(StartedLines + FinishedLines, because: "every line of this run is printed once");
	}

	private static IEnumerable<TestCaseData> FailuresBeforeTheRequestLeft() {
		static HttpRequestException Socket(System.Net.Sockets.SocketError error) =>
			new("connect failed", new System.Net.Sockets.SocketException((int)error));
		static HttpRequestException Marked(HttpRequestError error) => new(error, "connect failed");
		yield return new TestCaseData(Socket(System.Net.Sockets.SocketError.ConnectionRefused)).SetArgDisplayNames("refused");
		yield return new TestCaseData(Socket(System.Net.Sockets.SocketError.TryAgain)).SetArgDisplayNames("unknown host on Linux");
		yield return new TestCaseData(Socket(System.Net.Sockets.SocketError.NetworkUnreachable)).SetArgDisplayNames("network unreachable");
		yield return new TestCaseData(Socket(System.Net.Sockets.SocketError.HostUnreachable)).SetArgDisplayNames("host unreachable");
		yield return new TestCaseData(Marked(HttpRequestError.NameResolutionError)).SetArgDisplayNames("name resolution");
		yield return new TestCaseData(Marked(HttpRequestError.ConnectionError)).SetArgDisplayNames("connection");
		yield return new TestCaseData(Marked(HttpRequestError.SecureConnectionError)).SetArgDisplayNames("TLS handshake");
		yield return new TestCaseData(Marked(HttpRequestError.ProxyTunnelError)).SetArgDisplayNames("proxy tunnel");
	}

	[TestCaseSource(nameof(FailuresBeforeTheRequestLeft))]
	[Description("GH-2122 review: a failure while the connection was being made proves the installation request never reached the environment, so it is not reported as possibly running.")]
	public void Install_ShouldNotSayItMayStillRun_WhenTheRequestNeverLeft(HttpRequestException failure) {
		// Act
		Action act = () => Install(Breaks(new AggregateException(failure)), Baseline, Baseline, Baseline);

		// Assert
		act.Should().Throw<AggregateException>(because: "the request was never sent, so the installation did not start");
		Logged(nameof(ILogger.WriteError)).Should().NotContain(line => line.Contains("not confirmed"));
	}

	[Test]
	[Description("A failure that is not a lost answer leaves the installer as it did before.")]
	public void Install_ShouldThrow_WhenTheRequestFailsForAnotherReason() {
		// Act
		Action act = () => Install(Breaks(new UnauthorizedAccessException("login refused")), Baseline, Baseline, Baseline);

		// Assert
		act.Should().Throw<UnauthorizedAccessException>(because: "a refused login is not an unknown outcome");
	}

	[Test]
	[Description("An error page that comes back between two reads of the log is neither printed nor counted, so no line of the log is lost.")]
	public void Install_ShouldSkipTheErrorPage_WhenItComesBetweenTwoLogReads() {
		// Act
		bool result = Install(() => "{\"success\":true}", Baseline, ErrorPage, Baseline + StartedLines + FinishedLines);

		// Assert
		result.Should().BeTrue(because: "the service confirmed the installation");
		PrintedLog.Should().Be(StartedLines + FinishedLines, because: "every line of this run is printed once, and the page is not");
		Logged(nameof(ILogger.WriteWarning)).Should().BeEmpty(because: "the next read gave the log");
	}

	[Test]
	[Description("When the last read of the log gives an error page, one line says so, and the report file keeps the last log that was read.")]
	public void Install_ShouldSayTheLogWasNotRead_WhenTheLastReadGivesAnErrorPage() {
		// Arrange
		const string reportPath = "T:\\report.txt";

		// Act
		bool result = Install(() => "{\"success\":true}", Baseline, Baseline + StartedLines, ErrorPage, reportPath);

		// Assert
		result.Should().BeTrue(because: "the service confirmed the installation");
		PrintedLog.Should().Be(StartedLines, because: "the page is not the log");
		Logged(nameof(ILogger.WriteWarning)).Should().ContainSingle(because: "one line is enough")
			.Which.Should().StartWith("The installation log could not be read");
		FileSystem.File.ReadAllText(reportPath).Should().Be(Baseline + StartedLines,
			because: "an unreadable log must not replace the one already saved");
	}
}
