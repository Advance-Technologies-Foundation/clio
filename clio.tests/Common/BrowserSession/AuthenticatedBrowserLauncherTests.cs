using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Clio.Common;
using Clio.Common.BrowserSession;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Common.BrowserSession;

/// <summary>
/// Story 9 (browser-session-handoff): AuthenticatedBrowserLauncher unit tests for injectable logic
/// that does not require a real browser or CDP connection.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Common")]
public sealed class AuthenticatedBrowserLauncherTests {

	#region Tests: BuildShellUrl

	[Test]
	[Description("BuildShellUrl should append /Shell/ for NetCore environments to honour the session cookie.")]
	public void BuildShellUrl_ShouldUseShellPathWithoutPrefix_WhenNetCore() {
		// Arrange
		EnvironmentSettings env = new() { Uri = "https://dev.creatio.com", IsNetCore = true };

		// Act
		string result = AuthenticatedBrowserLauncher.BuildShellUrl(env);

		// Assert
		result.Should().Be("https://dev.creatio.com/Shell/",
			"because NetCore Creatio does not use the 0/ WebApp alias");
	}

	[Test]
	[Description("BuildShellUrl should append /0/Shell/ for NetFramework environments so the WebApp alias is honoured.")]
	public void BuildShellUrl_ShouldUseShellPathWithPrefix_WhenNetFramework() {
		// Arrange
		EnvironmentSettings env = new() { Uri = "https://on-prem.example.com", IsNetCore = false };

		// Act
		string result = AuthenticatedBrowserLauncher.BuildShellUrl(env);

		// Assert
		result.Should().Be("https://on-prem.example.com/0/Shell/",
			"because .NET Framework Creatio requires the 0/ WebApp alias prefix");
	}

	[Test]
	[Description("BuildShellUrl should strip a trailing slash from env.Uri to avoid double slashes.")]
	public void BuildShellUrl_ShouldStripTrailingSlash_WhenUriHasTrailingSlash() {
		// Arrange
		EnvironmentSettings env = new() { Uri = "https://dev.creatio.com/", IsNetCore = true };

		// Act
		string result = AuthenticatedBrowserLauncher.BuildShellUrl(env);

		// Assert
		result.Should().Be("https://dev.creatio.com/Shell/",
			"because a double slash would produce a malformed URL");
	}

	#endregion

	#region Tests: BuildSetCookieParams

	[Test]
	[Description("BuildSetCookieParams should use the cookie domain when one is present.")]
	public void BuildSetCookieParams_ShouldUseDomain_WhenCookieHasDomain() {
		// Arrange
		BrowserCookie cookie = new(".ASPXAUTH", "token", "dev.creatio.com", "/", true, false, "Lax", -1);

		// Act
		Dictionary<string, object> result = AuthenticatedBrowserLauncher.BuildSetCookieParams(cookie, "https://fallback.url");

		// Assert
		result.Should().ContainKey("domain", "because a cookie with a domain must be set on that domain")
			.WhoseValue.Should().Be("dev.creatio.com");
		result.Should().NotContainKey("url", "because url is only the fallback when domain is absent");
	}

	[Test]
	[Description("BuildSetCookieParams should fall back to the URL when the cookie has no domain.")]
	public void BuildSetCookieParams_ShouldUseUrl_WhenCookieHasNoDomain() {
		// Arrange
		BrowserCookie cookie = new("SessionCookie", "val", "", "/", false, false, "None", -1);

		// Act
		Dictionary<string, object> result = AuthenticatedBrowserLauncher.BuildSetCookieParams(cookie, "https://dev.creatio.com");

		// Assert
		result.Should().ContainKey("url", "because a cookie without a domain must be anchored to a URL")
			.WhoseValue.Should().Be("https://dev.creatio.com");
		result.Should().NotContainKey("domain", "because no domain was provided");
	}

	[Test]
	[Description("BuildSetCookieParams should propagate httpOnly=true so CDP preserves the HttpOnly flag.")]
	public void BuildSetCookieParams_ShouldSetHttpOnly_WhenCookieIsHttpOnly() {
		// Arrange
		BrowserCookie cookie = new(".ASPXAUTH", "token", "dev.creatio.com", "/", HttpOnly: true, Secure: false, "Lax", -1);

		// Act
		Dictionary<string, object> result = AuthenticatedBrowserLauncher.BuildSetCookieParams(cookie, "https://fallback");

		// Assert
		result.Should().ContainKey("httpOnly", "because HttpOnly cookies cannot be set via document.cookie — that is the whole point")
			.WhoseValue.Should().Be(true);
	}

	#endregion

	#region Tests: LaunchAsync storageState read (GitHub issue #2040)

	private static AuthenticatedBrowserLauncher BuildSutWithReadRetryWindow(IProcessExecutor executor,
		IFileSystem fileSystem, TimeSpan readRetryWindow) {
		IChromiumLocator locator = Substitute.For<IChromiumLocator>();
		locator.Locate().Returns("/usr/bin/chromium");
		return new AuthenticatedBrowserLauncher(locator, executor, fileSystem, Substitute.For<IHttpClientFactory>(),
			Substitute.For<ILogger>(), readRetryWindow);
	}

	// A launch that fails right after the storageState read, so reaching it proves the read succeeded
	// without driving a real browser.
	private static IProcessExecutor BuildNotStartingExecutor() {
		IProcessExecutor executor = Substitute.For<IProcessExecutor>();
		executor.FireAndForgetAsync(Arg.Any<ProcessExecutionOptions>())
			.Returns(Task.FromResult(new ProcessLaunchResult { Started = false, ErrorMessage = "not started" }));
		return executor;
	}

	private static string SessionJson() => StorageStateJson.Serialize(
		new StorageStateResult([new BrowserCookie(".ASPXAUTH", "v", "d", "/", true, false, "Lax", -1)]));

	[Test]
	[Description("LaunchAsync retries a storageState read refused with access denied — the Windows shape of another clio process atomically replacing the cached session — and proceeds once the read succeeds.")]
	public async Task LaunchAsync_ShouldRetryStorageStateRead_WhenReadIsDeniedTransiently() {
		// Arrange
		const string sessionPath = "/tmp/session.storageState.json";
		IFileSystem fs = Substitute.For<IFileSystem>();
		int reads = 0;
		fs.ReadAllText(sessionPath).Returns(_ => ++reads == 1
			? throw new UnauthorizedAccessException("Access to the path is denied.")
			: SessionJson());
		IProcessExecutor executor = BuildNotStartingExecutor();
		AuthenticatedBrowserLauncher sut = BuildSutWithReadRetryWindow(executor, fs, TimeSpan.FromSeconds(5));
		EnvironmentSettings env = new() { Uri = "https://dev.creatio.com", IsNetCore = true };

		// Act
		Func<Task> act = () => sut.LaunchAsync(env, sessionPath);

		// Assert
		await act.Should().ThrowAsync<InvalidOperationException>(
			"because once the retried read succeeds the launch proceeds to the browser start, which this test makes fail");
		fs.Received(2).ReadAllText(sessionPath);
		await executor.Received(1).FireAndForgetAsync(Arg.Any<ProcessExecutionOptions>());
	}

	[Test]
	[Description("LaunchAsync retries a storageState read refused with a sharing violation (IOException) and proceeds once the read succeeds.")]
	public async Task LaunchAsync_ShouldRetryStorageStateRead_WhenReadHitsSharingViolation() {
		// Arrange
		const string sessionPath = "/tmp/session.storageState.json";
		IFileSystem fs = Substitute.For<IFileSystem>();
		int reads = 0;
		fs.ReadAllText(sessionPath).Returns(_ => ++reads <= 2
			? throw new IOException("The process cannot access the file because it is being used by another process.")
			: SessionJson());
		IProcessExecutor executor = BuildNotStartingExecutor();
		AuthenticatedBrowserLauncher sut = BuildSutWithReadRetryWindow(executor, fs, TimeSpan.FromSeconds(5));
		EnvironmentSettings env = new() { Uri = "https://dev.creatio.com", IsNetCore = true };

		// Act
		Func<Task> act = () => sut.LaunchAsync(env, sessionPath);

		// Assert
		await act.Should().ThrowAsync<InvalidOperationException>(
			"because the read succeeds on the third attempt and the launch proceeds to the browser start");
		fs.Received(3).ReadAllText(sessionPath);
	}

	[Test]
	[Description("LaunchAsync stops retrying a storageState read that stays denied past the retry window and surfaces the original UnauthorizedAccessException unchanged, without launching a browser.")]
	public async Task LaunchAsync_ShouldPropagateOriginalException_WhenReadStaysDeniedPastRetryWindow() {
		// Arrange
		const string sessionPath = "/tmp/session.storageState.json";
		UnauthorizedAccessException denial = new("Access to the path is denied.");
		IFileSystem fs = Substitute.For<IFileSystem>();
		fs.ReadAllText(sessionPath).Returns(_ => throw denial);
		IProcessExecutor executor = BuildNotStartingExecutor();
		AuthenticatedBrowserLauncher sut = BuildSutWithReadRetryWindow(executor, fs, TimeSpan.FromMilliseconds(100));
		EnvironmentSettings env = new() { Uri = "https://dev.creatio.com", IsNetCore = true };

		// Act
		Func<Task> act = () => sut.LaunchAsync(env, sessionPath);

		// Assert
		(await act.Should().ThrowAsync<UnauthorizedAccessException>(
				"because a refusal that outlasts the bounded window is a real access problem and must surface"))
			.Which.Should().BeSameAs(denial, "because the last refusal propagates unchanged, not wrapped");
		fs.ReceivedCalls().Should().HaveCountGreaterThan(1,
			"because the read is retried within the window before the refusal is surfaced");
		await executor.DidNotReceive().FireAndForgetAsync(Arg.Any<ProcessExecutionOptions>());
	}

	[Test]
	[Description("LaunchAsync never retries a storageState read that fails because the file is missing — that is a real error, not a transient refusal.")]
	public async Task LaunchAsync_ShouldNotRetryStorageStateRead_WhenFileIsMissing() {
		// Arrange
		const string sessionPath = "/tmp/session.storageState.json";
		IFileSystem fs = Substitute.For<IFileSystem>();
		fs.ReadAllText(sessionPath).Returns(_ => throw new FileNotFoundException("missing", sessionPath));
		IProcessExecutor executor = BuildNotStartingExecutor();
		AuthenticatedBrowserLauncher sut = BuildSutWithReadRetryWindow(executor, fs, TimeSpan.FromSeconds(5));
		EnvironmentSettings env = new() { Uri = "https://dev.creatio.com", IsNetCore = true };

		// Act
		Func<Task> act = () => sut.LaunchAsync(env, sessionPath);

		// Assert
		await act.Should().ThrowAsync<FileNotFoundException>(
			"because a missing session file is not a transient refusal and must fail at once");
		fs.Received(1).ReadAllText(sessionPath);
	}

	#endregion

	#region Tests: LaunchAsync error paths

	private static AuthenticatedBrowserLauncher BuildSut(
		IChromiumLocator? locator = null,
		IProcessExecutor? executor = null,
		IFileSystem? fileSystem = null,
		IHttpClientFactory? httpFactory = null) {
		locator ??= Substitute.For<IChromiumLocator>();
		executor ??= Substitute.For<IProcessExecutor>();
		fileSystem ??= Substitute.For<IFileSystem>();
		httpFactory ??= Substitute.For<IHttpClientFactory>();
		ILogger logger = Substitute.For<ILogger>();
		return new AuthenticatedBrowserLauncher(locator, executor, fileSystem, httpFactory, logger);
	}

	[Test]
	[Description("LaunchAsync should throw when the browser process fails to start, not silently continue.")]
	public async Task LaunchAsync_ShouldThrow_WhenProcessDoesNotStart() {
		// Arrange
		IChromiumLocator locator = Substitute.For<IChromiumLocator>();
		locator.Locate().Returns("/usr/bin/chromium");
		IProcessExecutor executor = Substitute.For<IProcessExecutor>();
		executor.FireAndForgetAsync(Arg.Any<ProcessExecutionOptions>())
			.Returns(Task.FromResult(new ProcessLaunchResult { Started = false, ErrorMessage = "binary not found" }));
		IFileSystem fs = Substitute.For<IFileSystem>();
		fs.ReadAllText(Arg.Any<string>()).Returns(StorageStateJson.Serialize(
			new StorageStateResult([new BrowserCookie(".ASPXAUTH", "v", "d", "/", true, false, "Lax", -1)])));
		AuthenticatedBrowserLauncher sut = BuildSut(locator, executor, fs);
		EnvironmentSettings env = new() { Uri = "https://dev.creatio.com", IsNetCore = true };

		// Act
		Func<Task> act = () => sut.LaunchAsync(env, "/tmp/session.storageState.json");

		// Assert
		await act.Should().ThrowAsync<InvalidOperationException>(
			"because a failed launch must be surfaced immediately rather than proceeding to CDP");
	}

	[Test]
	[Description("LaunchAsync should throw when DevToolsActivePort never appears within the timeout budget.")]
	public async Task LaunchAsync_ShouldThrow_WhenDevToolsPortFileNeverAppears() {
		// Arrange
		IChromiumLocator locator = Substitute.For<IChromiumLocator>();
		locator.Locate().Returns("/usr/bin/chromium");
		IProcessExecutor executor = Substitute.For<IProcessExecutor>();
		executor.FireAndForgetAsync(Arg.Any<ProcessExecutionOptions>())
			.Returns(Task.FromResult(new ProcessLaunchResult { Started = true, ProcessId = 12345 }));
		IFileSystem fs = Substitute.For<IFileSystem>();
		fs.ReadAllText(Arg.Any<string>()).Returns(StorageStateJson.Serialize(
			new StorageStateResult([new BrowserCookie(".ASPXAUTH", "v", "d", "/", true, false, "Lax", -1)])));
		// Port file never appears.
		fs.ExistsFile(Arg.Any<string>()).Returns(false);
		AuthenticatedBrowserLauncher sut = BuildSut(locator, executor, fs);
		EnvironmentSettings env = new() { Uri = "https://dev.creatio.com", IsNetCore = true };
		using CancellationTokenSource cts = new();
		cts.Cancel(); // pre-cancelled so the poll loop aborts immediately without a 20s wait

		// Act
		Func<Task> act = () => sut.LaunchAsync(env, "/tmp/session.storageState.json", cts.Token);

		// Assert
		await act.Should().ThrowAsync<OperationCanceledException>(
			"because a cancelled token during port-file polling should propagate the cancellation");
	}

	[Test]
	[Description("LaunchAsync should throw when no CDP page target is found within the timeout budget.")]
	public async Task LaunchAsync_ShouldThrow_WhenPageTargetNeverAppears() {
		// Arrange
		IChromiumLocator locator = Substitute.For<IChromiumLocator>();
		locator.Locate().Returns("/usr/bin/chromium");
		IProcessExecutor executor = Substitute.For<IProcessExecutor>();
		executor.FireAndForgetAsync(Arg.Any<ProcessExecutionOptions>())
			.Returns(Task.FromResult(new ProcessLaunchResult { Started = true, ProcessId = 12345 }));
		IFileSystem fs = Substitute.For<IFileSystem>();
		fs.ReadAllText(Arg.Any<string>()).Returns(callInfo => {
			string path = callInfo.Arg<string>();
			// Port file content: first line is the port number.
			return path.EndsWith("DevToolsActivePort") ? "9222\n/devtools/browser/..." : StorageStateJson.Serialize(
				new StorageStateResult([new BrowserCookie(".ASPXAUTH", "v", "d", "/", true, false, "Lax", -1)]));
		});
		fs.ExistsFile(Arg.Any<string>()).Returns(callInfo =>
			callInfo.Arg<string>().EndsWith("DevToolsActivePort"));
		// HttpClient for /json will fail (the localhost port doesn't actually exist in unit tests).
		IHttpClientFactory httpFactory = Substitute.For<IHttpClientFactory>();
		httpFactory.CreateClient(Arg.Any<string>())
			.Returns(_ => new HttpClient(new ThrowingHandler()));
		AuthenticatedBrowserLauncher sut = BuildSut(locator, executor, fs, httpFactory);
		EnvironmentSettings env = new() { Uri = "https://dev.creatio.com", IsNetCore = true };
		using CancellationTokenSource cts = new();
		cts.Cancel(); // pre-cancelled so the poll loop aborts immediately without a 4s wait

		// Act
		Func<Task> act = () => sut.LaunchAsync(env, "/tmp/session.storageState.json", cts.Token);

		// Assert
		await act.Should().ThrowAsync<OperationCanceledException>(
			"because a cancelled token while polling for a CDP page target should propagate the cancellation");
	}

	/// <summary>Stub handler that always throws HttpRequestException, simulating a port that is not listening.</summary>
	private sealed class ThrowingHandler : HttpMessageHandler {
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
			Task.FromException<HttpResponseMessage>(new HttpRequestException("connection refused (unit test)"));
	}

	#endregion
}
