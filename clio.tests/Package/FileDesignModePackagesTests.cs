using System.Threading;
using Clio.Common;
using Clio.Common.Responses;
using Clio.Package;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Package;

/// <summary>
/// Covers the failure reporting of the file-system-mode package loader: every branch that does not load
/// the packages must be observable by the caller, because both <c>pkg-to-db</c> and
/// <c>pkg-to-file-system</c> derive their exit code from the returned value.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Package")]
public class FileDesignModePackagesTests {

	#region Constants: Private

	private const string GetIsFileDesignModeUrl = "/ServiceModel/WorkspaceExplorerService.svc/GetIsFileDesignMode";
	private const string LoadPackagesToDbUrl = "/ServiceModel/AppInstallerService.svc/LoadPackagesToDB";
	private const string LoadPackagesToFileSystemUrl = "/ServiceModel/AppInstallerService.svc/LoadPackagesToFileSystem";

	#endregion

	#region Fields: Private

	private IApplicationClient _applicationClient;
	private IJsonConverter _jsonConverter;
	private ILogger _logger;
	private FileDesignModeFileDesignModePackages _sut;

	#endregion

	#region Methods: Private

	private void ArrangeFileDesignModeProbe(bool success, bool value) {
		_applicationClient
			.ExecutePostRequest(GetIsFileDesignModeUrl, string.Empty, Timeout.Infinite, Arg.Any<int>(), Arg.Any<int>())
			.Returns("is-file-design-mode-response");
		_jsonConverter.DeserializeObject<BoolResponse>("is-file-design-mode-response")
			.Returns(new BoolResponse {
				Success = success,
				Value = value,
				ErrorInfo = success
					? null
					: new ErrorInfo {
						Message = "probe refused",
						ErrorCode = "ProbeError"
					}
			});
	}

	private void ArrangeLoadResponse(string endpointUrl, bool success) {
		_applicationClient
			.ExecutePostRequest(endpointUrl, string.Empty, Timeout.Infinite, Arg.Any<int>(), Arg.Any<int>())
			.Returns("load-response");
		_jsonConverter.DeserializeObject<PackageSynchronizationResponse>("load-response")
			.Returns(new PackageSynchronizationResponse {
				Success = success,
				ErrorInfo = success
					? null
					: new ErrorInfo {
						Message = "platform refused the load",
						ErrorCode = "LoadError"
					}
			});
	}

	#endregion

	#region Methods: Public

	[TestCase(true)]
	[TestCase(false)]
	[Description("Item errors override overall success for both package synchronization directions.")]
	public void LoadPackages_ShouldReportFailure_WhenSuccessfulResponseContainsItemErrors(bool toDatabase) {
		// Arrange
		ArrangeFileDesignModeProbe(success: true, value: true);
		string endpoint = toDatabase ? LoadPackagesToDbUrl : LoadPackagesToFileSystemUrl;
		ArrangeLoadResponse(endpoint, success: true);
		PackageSynchronizationResponse response = Newtonsoft.Json.JsonConvert.DeserializeObject<PackageSynchronizationResponse>(
			"""{"success":true,"changes":[],"errors":[{"workspaceItem":{"name":"LookupBinding"},"errorInfo":{"message":"Unsupported descriptor property","errorCode":"InvalidDescriptor"}}]}""");
		_jsonConverter.DeserializeObject<PackageSynchronizationResponse>("load-response").Returns(response);

		// Act
		FileDesignModeLoadResult result = toDatabase ? _sut.LoadPackagesToDb() : _sut.LoadPackagesToFileSystem();

		// Assert
		result.Should().Be(FileDesignModeLoadResult.LoadRefused,
			because: "partial synchronization must not be reported as a completed import or export");
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains("LookupBinding") && message.Contains("Unsupported descriptor property")));
		_logger.DidNotReceive().WriteLine(Arg.Is<string>(message => message.Contains("completed")));
		_logger.DidNotReceive().WriteInfo(Arg.Is<string>(message => message.Contains("completed")));
	}

	[Test]
	[Description("A failed synchronization retains both the overall error and item diagnostics.")]
	public void LoadPackagesToDb_ShouldRetainOverallError_WhenItemErrorsAreAlsoPresent() {
		// Arrange
		ArrangeFileDesignModeProbe(success: true, value: true);
		ArrangeLoadResponse(LoadPackagesToDbUrl, success: false);
		_jsonConverter.DeserializeObject<PackageSynchronizationResponse>("load-response")
			.Returns(new PackageSynchronizationResponse {
				Success = false,
				ErrorInfo = new ErrorInfo { Message = "overall failure" },
				Errors = [new PackageSynchronizationError { ErrorInfo = new ErrorInfo { Message = "item failure" } }]
			});

		// Act
		FileDesignModeLoadResult result = _sut.LoadPackagesToDb();

		// Assert
		result.Should().Be(FileDesignModeLoadResult.LoadRefused, because: "both diagnostics describe a failed synchronization");
		_logger.Received().WriteError(Arg.Is<string>(message => message.Contains("overall failure")));
		_logger.Received().WriteError(Arg.Is<string>(message => message.Contains("item failure")));
	}

	[SetUp]
	public void SetUp() {
		_applicationClient = Substitute.For<IApplicationClient>();
		_jsonConverter = Substitute.For<IJsonConverter>();
		_logger = Substitute.For<ILogger>();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(Arg.Any<string>()).Returns(callInfo => callInfo.Arg<string>());
		_sut = new FileDesignModeFileDesignModePackages(_applicationClient, _jsonConverter, _logger, serviceUrlBuilder);
	}

	[TearDown]
	public void TearDown() {
		_applicationClient.ClearReceivedCalls();
		_jsonConverter.ClearReceivedCalls();
		_logger.ClearReceivedCalls();
	}

	[Test]
	[Description("LoadPackagesToDb reports a disabled file design mode without writing an error, because whether that state is a failure is the caller's decision, and skips the load request")]
	public void LoadPackagesToDb_ShouldReportFailure_WhenFileDesignModeIsDisabled() {
		// Arrange
		ArrangeFileDesignModeProbe(success: true, value: false);

		// Act
		FileDesignModeLoadResult result = _sut.LoadPackagesToDb();

		// Assert
		result.Should().Be(FileDesignModeLoadResult.FileDesignModeDisabled,
			because: "an environment with disabled file design mode cannot load packages, and the caller must " +
			"be able to tell that state apart from a load the platform refused");
		_logger.DidNotReceive().WriteError(Arg.Any<string>());
		_applicationClient.DidNotReceive().ExecutePostRequest(LoadPackagesToDbUrl, Arg.Any<string>(),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("LoadPackagesToDb reports failure when the platform rejects the load request")]
	public void LoadPackagesToDb_ShouldReportFailure_WhenPlatformRejectsTheLoad() {
		// Arrange
		ArrangeFileDesignModeProbe(success: true, value: true);
		ArrangeLoadResponse(LoadPackagesToDbUrl, success: false);

		// Act
		FileDesignModeLoadResult result = _sut.LoadPackagesToDb();

		// Assert
		result.Should().Be(FileDesignModeLoadResult.LoadRefused,
			because: "a load the platform refused did not happen and must not be reported as a completed load");
		_logger.Received(1).WriteError(Arg.Is<string>(message => message.Contains("platform refused the load")));
	}

	[Test]
	[Description("LoadPackagesToDb reports failure and does not claim disabled file design mode when the mode probe itself fails")]
	public void LoadPackagesToDb_ShouldReportFailure_WhenFileDesignModeProbeFails() {
		// Arrange
		ArrangeFileDesignModeProbe(success: false, value: false);

		// Act
		FileDesignModeLoadResult result = _sut.LoadPackagesToDb();

		// Assert
		result.Should().Be(FileDesignModeLoadResult.FileDesignModeUnknown,
			because: "an unreadable file design mode state leaves the load unperformed and must reach the caller " +
			"as its own failure rather than as a known disabled state");
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains("Get file design mode ended with error") && message.Contains("probe refused")));
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains("file design mode state is unknown")));
		_logger.DidNotReceive().WriteError(Arg.Is<string>(message => message.Contains("disabled file design mode")));
		_applicationClient.DidNotReceive().ExecutePostRequest(LoadPackagesToDbUrl, Arg.Any<string>(),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("LoadPackagesToDb reports the probe failure as an unknown mode instead of crashing when the server answers Success=false with no ErrorInfo")]
	public void LoadPackagesToDb_ShouldReportUnknownMode_WhenTheProbeFailsWithoutErrorInfo() {
		// Arrange - neither arrange helper can produce this shape: both populate ErrorInfo whenever
		// Success is false, which is exactly why the null guard was unreachable from the suite.
		_applicationClient
			.ExecutePostRequest(GetIsFileDesignModeUrl, string.Empty, Timeout.Infinite, Arg.Any<int>(), Arg.Any<int>())
			.Returns("is-file-design-mode-response");
		_jsonConverter.DeserializeObject<BoolResponse>("is-file-design-mode-response")
			.Returns(new BoolResponse { Success = false, Value = false, ErrorInfo = null });

		// Act
		FileDesignModeLoadResult result = _sut.LoadPackagesToDb();

		// Assert
		result.Should().Be(FileDesignModeLoadResult.FileDesignModeUnknown,
			because: "a response that carries no error detail still leaves the mode unread, and the caller has "
				+ "to get that as a result rather than as a NullReferenceException");
		_logger.Received(1).WriteError(Arg.Is<string>(message =>
			message.Contains("Get file design mode ended with error") && message.Contains("unknown error")));
		_applicationClient.DidNotReceive().ExecutePostRequest(LoadPackagesToDbUrl, Arg.Any<string>(),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("LoadPackagesToDb reports a refused load instead of crashing when the server answers Success=false with no ErrorInfo")]
	public void LoadPackagesToDb_ShouldReportRefusedLoad_WhenTheLoadFailsWithoutErrorInfo() {
		// Arrange
		ArrangeFileDesignModeProbe(success: true, value: true);
		_applicationClient
			.ExecutePostRequest(LoadPackagesToDbUrl, string.Empty, Timeout.Infinite, Arg.Any<int>(), Arg.Any<int>())
			.Returns("load-response");
		_jsonConverter.DeserializeObject<PackageSynchronizationResponse>("load-response")
			.Returns(new PackageSynchronizationResponse { Success = false, ErrorInfo = null });

		// Act
		FileDesignModeLoadResult result = _sut.LoadPackagesToDb();

		// Assert
		result.Should().Be(FileDesignModeLoadResult.LoadRefused,
			because: "the load did not happen, and a missing error detail must not turn that into a crash");
		_logger.Received(1).WriteError(Arg.Is<string>(message => message.Contains("unknown error")));
	}

	[Test]
	[Description("LoadPackagesToDb reports success when file design mode is enabled and the platform completes the load")]
	public void LoadPackagesToDb_ShouldReportSuccess_WhenPlatformCompletesTheLoad() {
		// Arrange
		ArrangeFileDesignModeProbe(success: true, value: true);
		ArrangeLoadResponse(LoadPackagesToDbUrl, success: true);

		// Act
		FileDesignModeLoadResult result = _sut.LoadPackagesToDb();

		// Assert
		result.Should().Be(FileDesignModeLoadResult.Completed,
			because: "a completed load must be reported as a success");
		_logger.DidNotReceive().WriteError(Arg.Any<string>());
	}

	[TestCase("[\"UsrPkg\"]", "UsrPkg")]
	[TestCase("")]
	[Description("LoadPackagesToDb sends the given package names as a bare JSON array, and an empty body, which means every package, when there are none.")]
	public void LoadPackagesToDb_ShouldSendPackageNamesAsArray(string expectedBody, params string[] packageNames) {
		// Arrange
		ArrangeFileDesignModeProbe(success: true, value: true);
		_applicationClient.ExecutePostRequest(LoadPackagesToDbUrl, Arg.Any<string>(), Timeout.Infinite, Arg.Any<int>(), Arg.Any<int>())
			.Returns("load-response");
		_jsonConverter.DeserializeObject<PackageSynchronizationResponse>("load-response")
			.Returns(new PackageSynchronizationResponse { Success = true });

		// Act
		FileDesignModeLoadResult result = _sut.LoadPackagesToDb(packageNames);

		// Assert
		result.Should().Be(FileDesignModeLoadResult.Completed, because: "the platform completed the load");
		_applicationClient.Received(1).ExecutePostRequest(LoadPackagesToDbUrl, expectedBody, Timeout.Infinite,
			Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("LoadPackagesToFileSystem reports a disabled file design mode without writing an error, mirroring the database direction")]
	public void LoadPackagesToFileSystem_ShouldReportFailure_WhenFileDesignModeIsDisabled() {
		// Arrange
		ArrangeFileDesignModeProbe(success: true, value: false);

		// Act
		FileDesignModeLoadResult result = _sut.LoadPackagesToFileSystem();

		// Assert
		result.Should().Be(FileDesignModeLoadResult.FileDesignModeDisabled,
			because: "the file system export shares the failure reporting of the database import");
		_logger.DidNotReceive().WriteError(Arg.Any<string>());
		_applicationClient.DidNotReceive().ExecutePostRequest(LoadPackagesToFileSystemUrl, Arg.Any<string>(),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("LoadPackagesToFileSystem reports success when file design mode is enabled and the platform completes the export")]
	public void LoadPackagesToFileSystem_ShouldReportSuccess_WhenPlatformCompletesTheExport() {
		// Arrange
		ArrangeFileDesignModeProbe(success: true, value: true);
		ArrangeLoadResponse(LoadPackagesToFileSystemUrl, success: true);

		// Act
		FileDesignModeLoadResult result = _sut.LoadPackagesToFileSystem();

		// Assert
		result.Should().Be(FileDesignModeLoadResult.Completed,
			because: "a completed export must be reported as a success");
		_logger.DidNotReceive().WriteError(Arg.Any<string>());
	}

	[TestCase(true)]
	[TestCase(false)]
	[Description("GetIsFileDesignModeEnabled returns the state the environment reported, read with one bounded request and no retries.")]
	public void GetIsFileDesignModeEnabled_ShouldReturnReportedState_WithOneBoundedRequest(bool enabled) {
		// Arrange
		_applicationClient
			.ExecutePostRequest(GetIsFileDesignModeUrl, string.Empty, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("state-response");
		_jsonConverter.DeserializeObject<BoolResponse>("state-response")
			.Returns(new BoolResponse { Success = true, Value = enabled });

		// Act
		bool? result = _sut.GetIsFileDesignModeEnabled();

		// Assert
		result.Should().Be(enabled, because: "the reported state is passed through unchanged");
		_applicationClient.Received(1).ExecutePostRequest(GetIsFileDesignModeUrl, string.Empty,
			Arg.Is<int>(timeout => timeout != Timeout.Infinite), 1, Arg.Any<int>());
		_logger.ReceivedCalls().Should().BeEmpty(
			because: "the caller decides what to tell the user, so the read itself writes nothing to the log");
	}

	[Test]
	[Description("GetIsFileDesignModeEnabled returns null instead of false when the environment answers with success false.")]
	public void GetIsFileDesignModeEnabled_ShouldReturnNull_WhenTheEnvironmentRefusesTheRead() {
		// Arrange
		_applicationClient
			.ExecutePostRequest(GetIsFileDesignModeUrl, string.Empty, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("state-response");
		_jsonConverter.DeserializeObject<BoolResponse>("state-response")
			.Returns(new BoolResponse { Success = false, Value = false });

		// Act
		bool? result = _sut.GetIsFileDesignModeEnabled();

		// Assert
		result.Should().BeNull(
			because: "a refused read says nothing about the mode, and reporting it as disabled would hide the warning");
	}

	[Test]
	[Description("GetIsFileDesignModeEnabled returns null and does not throw when the request fails in transport.")]
	public void GetIsFileDesignModeEnabled_ShouldReturnNull_WhenTheRequestThrows() {
		// Arrange
		_applicationClient
			.ExecutePostRequest(GetIsFileDesignModeUrl, string.Empty, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(_ => throw new System.Net.Http.HttpRequestException("connection reset"));

		// Act
		System.Func<bool?> act = () => _sut.GetIsFileDesignModeEnabled();

		// Assert
		act.Should().NotThrow(
			because: "the caller has already committed a write and must not fail, or it would retry a non-idempotent change");
		act().Should().BeNull(because: "a failed read is an unknown state");
	}

	[Test]
	[Description("GetIsFileDesignModeEnabled returns null when the answer is not a BoolResponse, for example an HTML error page.")]
	public void GetIsFileDesignModeEnabled_ShouldReturnNull_WhenTheAnswerCannotBeParsed() {
		// Arrange
		_applicationClient
			.ExecutePostRequest(GetIsFileDesignModeUrl, string.Empty, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("<html>error</html>");
		_jsonConverter.DeserializeObject<BoolResponse>("<html>error</html>")
			.Returns(_ => throw new Newtonsoft.Json.JsonReaderException("Unexpected character"));

		// Act
		bool? result = _sut.GetIsFileDesignModeEnabled();

		// Assert
		result.Should().BeNull(because: "an unreadable answer is an unknown state, not an exception");
	}

	#endregion

}
