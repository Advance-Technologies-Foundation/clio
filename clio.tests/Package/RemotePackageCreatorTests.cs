using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Common;
using Clio.Common.Responses;
using Clio.Package;
using Clio.Package.Responses;
using FluentAssertions;
using Newtonsoft.Json.Linq;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;
using WorkspacePackageDto = Clio.Package.WorkspacePackageDto;

namespace Clio.Tests.Package;

[TestFixture]
[Category("Unit")]
[Property("Module", "Package")]
public class RemotePackageCreatorTests
{

	#region Constants: Private

	private const string CreateUrl = "https://stub/CreatePackage";
	private const string CreateInAppUrl = "https://stub/CreatePackageInApp";
	private const string PropertiesUrl = "https://stub/GetPackageProperties";

	#endregion

	#region Fields: Private

	private IApplicationClient _applicationClient;
	private IApplicationPackageListProvider _packageListProvider;
	private IPackageDependencyManager _dependencyManager;
	private ISysSettingsManager _sysSettingsManager;
	private IApplicationInfoService _applicationInfoService;
	private EnvironmentSettings _environmentSettings;
	private RemotePackageCreator _creator;
	private string _createUrl;
	private string _createBody;

	#endregion

	#region Setup/Teardown

	[SetUp]
	public void Init() {
		_applicationClient = Substitute.For<IApplicationClient>();
		_packageListProvider = Substitute.For<IApplicationPackageListProvider>();
		_dependencyManager = Substitute.For<IPackageDependencyManager>();
		_sysSettingsManager = Substitute.For<ISysSettingsManager>();
		_applicationInfoService = Substitute.For<IApplicationInfoService>();
		_environmentSettings = new EnvironmentSettings();
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.CreatePackage).Returns(CreateUrl);
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.CreatePackageInApp).Returns(CreateInAppUrl);
		serviceUrlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetPackageProperties).Returns(PropertiesUrl);
		_sysSettingsManager.GetSysSettingValueByCode("SchemaNamePrefix").Returns("Usr");
		_packageListProvider.GetPackages("{}").Returns([Installed("CrtBase"), Installed("CrtUIv2")]);
		_createUrl = null;
		_createBody = null;
		_applicationClient.ExecuteNonReplayablePostRequest(Arg.Any<string>(), Arg.Any<string>())
			.Returns(call => {
				(_createUrl, _createBody) = (call.ArgAt<string>(0), call.ArgAt<string>(1));
				return "{\"success\":true}";
			});
		_creator = new RemotePackageCreator(_applicationClient, serviceUrlBuilder, _packageListProvider,
			_dependencyManager, _sysSettingsManager, _applicationInfoService, _environmentSettings);
	}

	#endregion

	#region Methods: Private

	private static PackageInfo Installed(string name) =>
		new(new PackageDescriptor { Name = name, UId = Guid.NewGuid(), PackageVersion = "1.0.0" }, string.Empty, []);

	private void ArrangeReadBack(string name, int installType, params string[] dependencies) {
		ReadBackCall()
			.Returns(new PackagePropertiesResponse {
				Success = true,
				Package = new WorkspacePackageDto {
					Name = name,
					DependsOnPackages = dependencies.Select(d => new WorkspacePackageDto { Name = d }).ToList(),
					AdditionalData = new Dictionary<string, JToken> {
						["maintainer"] = "Customer",
						["description"] = "desc",
						["installType"] = installType,
						["type"] = 0
					}
				}
			});
	}

	private PackagePropertiesResponse ReadBackCall() =>
		_applicationClient.ExecutePostRequest<PackagePropertiesResponse>(PropertiesUrl, Arg.Any<string>(),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());

	private void ArrangeCreateFailure(Exception exception) =>
		_applicationClient.ExecuteNonReplayablePostRequest(CreateUrl, Arg.Any<string>()).Throws(exception);

	private void ArrangeCreateAnswer(string answer) =>
		_applicationClient.ExecuteNonReplayablePostRequest(CreateUrl, Arg.Any<string>()).Returns(answer);

	private void ArrangeReadBackError(string errorCode, string message = "Error in the application.") =>
		ReadBackCall().Returns(new PackagePropertiesResponse {
			Success = false, ErrorInfo = new Clio.Common.Responses.ErrorInfo { ErrorCode = errorCode, Message = message }
		});

	private void ArrangePackageIsAbsent() => ArrangeReadBackError("ItemNotFoundException");

	private static IEnumerable<TestCaseData> FailuresAfterSending() {
		yield return new TestCaseData(new TaskCanceledException("timed out")).SetArgDisplayNames("TaskCanceled");
		yield return new TestCaseData(new OperationCanceledException("timed out")).SetArgDisplayNames("OperationCanceled");
		yield return new TestCaseData(new TimeoutException("timed out")).SetArgDisplayNames("Timeout");
		yield return new TestCaseData(new WebException("timed out", WebExceptionStatus.Timeout))
			.SetArgDisplayNames("WebExceptionTimeout");
		yield return new TestCaseData(new AggregateException(new TaskCanceledException("timed out")))
			.SetArgDisplayNames("AggregatedTaskCanceled");
		yield return new TestCaseData(new HttpRequestException("timed out",
				new SocketException((int)SocketError.TimedOut)))
			.SetArgDisplayNames("SocketTimedOut");
		yield return new TestCaseData(new HttpRequestException("connection reset",
				new SocketException((int)SocketError.ConnectionReset)))
			.SetArgDisplayNames("ConnectionReset");
		yield return new TestCaseData(new HttpRequestException("no data",
				new SocketException((int)SocketError.NoData)))
			.SetArgDisplayNames("NoData");
		yield return new TestCaseData(new WebException("connection reset", new HttpRequestException("connection reset"),
				WebExceptionStatus.ConnectFailure, null))
			.SetArgDisplayNames("WebExceptionWrappingAReset");
		yield return new TestCaseData(new AggregateException(
				new SocketException((int)SocketError.ConnectionRefused),
				new SocketException((int)SocketError.ConnectionReset)))
			.SetArgDisplayNames("AggregatedRefusedAndReset");
	}

	private static IEnumerable<TestCaseData> NeverSentFailures() {
		yield return new TestCaseData(new AggregateException(new HttpRequestException("refused",
				new SocketException((int)SocketError.ConnectionRefused))))
			.SetArgDisplayNames("AggregatedConnectionRefused");
		yield return new TestCaseData(new HttpRequestException("unknown host",
				new SocketException((int)SocketError.HostNotFound)))
			.SetArgDisplayNames("HostNotFound");
		yield return new TestCaseData(new HttpRequestException("name resolution failed for now",
				new SocketException((int)SocketError.TryAgain)))
			.SetArgDisplayNames("TryAgain");
		yield return new TestCaseData(new HttpRequestException(HttpRequestError.NameResolutionError, "unknown host"))
			.SetArgDisplayNames("NameResolutionError");
		yield return new TestCaseData(new WebException("refused",
				new HttpRequestException("refused", new SocketException((int)SocketError.ConnectionRefused)),
				WebExceptionStatus.ConnectFailure, null))
			.SetArgDisplayNames("WebExceptionConnectionRefused");
		yield return new TestCaseData(new WebException("unknown host", WebExceptionStatus.NameResolutionFailure))
			.SetArgDisplayNames("WebExceptionNameResolution");
	}

	private static RemotePackageCreateRequest Request(string name, string[] dependencies = null,
		string applicationCode = null) =>
		new(name, "desc", dependencies ?? [], applicationCode);

	#endregion

	[Test]
	[Description("Prepends the environment's SchemaNamePrefix and posts a general, required package to PackageService CreatePackage.")]
	public void Create_ShouldPrefixTheNameAndPostToCreatePackage_WhenNameHasNoPrefix() {
		// Arrange
		ArrangeReadBack("UsrCalls", 0);

		// Act
		RemotePackageCreateResult result = _creator.Create(Request("Calls"));

		// Assert
		result.PackageName.Should().Be("UsrCalls", because: "the environment prefix is added when the name lacks it");
		result.Type.Should().Be(0, because: "the stored package type is read back from the package properties");
		_createUrl.Should().Be(CreateUrl, because: "a package without an application code is standalone");
		JObject body = JObject.Parse(_createBody);
		body["name"]!.Value<string>().Should().Be("UsrCalls", because: "the prefixed name is what the platform stores");
		body["type"]!.Value<int>().Should().Be(0, because: "the Configuration section creates a general package");
		body["installBehavior"]!.Value<int>().Should().Be(0, because: "a new package is required, not optional");
		Guid.Parse(body["uId"]!.Value<string>()!).Should().Be(result.PackageUId,
			because: "the UId clio sends is the one it reads back and reports");
	}

	[Test]
	[Description("Keeps a name that already starts with the prefix in any letter case instead of prefixing it twice.")]
	public void Create_ShouldNotPrefixTwice_WhenNameAlreadyStartsWithPrefix() {
		// Arrange
		ArrangeReadBack("usrCalls", 0);

		// Act
		_creator.Create(Request("usrCalls"));

		// Assert
		JObject.Parse(_createBody)["name"]!.Value<string>().Should().Be("usrCalls",
			because: "prefixing an already-prefixed name would produce UsrusrCalls");
	}

	[Test]
	[Description("Uses the name as given when the environment has no SchemaNamePrefix.")]
	public void Create_ShouldUseTheNameAsGiven_WhenEnvironmentHasNoPrefix() {
		// Arrange
		_sysSettingsManager.GetSysSettingValueByCode("SchemaNamePrefix").Returns(string.Empty);
		ArrangeReadBack("Calls", 0);

		// Act
		_creator.Create(Request("Calls"));

		// Assert
		JObject.Parse(_createBody)["name"]!.Value<string>().Should().Be("Calls",
			because: "there is no prefix to add");
	}

	[Test]
	[Description("Refuses a name that already exists, matched case-insensitively after prefixing, without sending the create request.")]
	public void Create_ShouldRefuseAndCreateNothing_WhenPackageAlreadyExists() {
		// Arrange
		_packageListProvider.GetPackages("{}").Returns([Installed("UsrCalls")]);

		// Act
		Action act = () => _creator.Create(Request("calls"));

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "an existing package must never be overwritten")
			.WithMessage("*already exists*Nothing was created*");
		_createUrl.Should().BeNull(because: "the refusal happens before anything is written");
	}

	[Test]
	[Description("Refuses when a requested dependency is not installed, naming it, without sending the create request.")]
	public void Create_ShouldRefuseAndCreateNothing_WhenDependencyIsMissing() {
		// Act
		Action act = () => _creator.Create(Request("Calls", ["CrtBase", "NoSuchPkg"]));

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "a package with a dangling dependency cannot be saved")
			.WithMessage("*NoSuchPkg*Nothing was created*");
		_createUrl.Should().BeNull(because: "dependencies are resolved before the package is created");
	}

	[Test]
	[Description("Relays the environment's refusal with its message when CreatePackage answers success=false.")]
	public void Create_ShouldThrowWithTheServerMessage_WhenEnvironmentRefuses() {
		// Arrange
		_applicationClient.ExecuteNonReplayablePostRequest(CreateUrl, Arg.Any<string>())
			.Returns("{\"success\":false,\"errorInfo\":{\"message\":\"Invalid package name\"}}");

		// Act
		Action act = () => _creator.Create(Request("Calls"));

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "the platform rejected the package")
			.WithMessage("*Invalid package name*");
	}

	[Test]
	[Description("Applies the dependencies with a second request after creation, because CreatePackage ignores dependsOnPackages, and reports the readback.")]
	public void Create_ShouldApplyDependenciesAfterCreation_AndReturnTheReadback() {
		// Arrange
		ArrangeReadBack("UsrCalls", 0, "CrtBase", "CrtUIv2");

		// Act
		RemotePackageCreateResult result = _creator.Create(Request("Calls", ["CrtBase", "crtuiv2", "CrtBase"]));

		// Assert
		_dependencyManager.Received(1).AddDependencies("UsrCalls",
			Arg.Is<IEnumerable<PackageDependencySpec>>(specs =>
				specs.Select(spec => spec.Name).SequenceEqual(new[] { "CrtBase", "crtuiv2" })));
		result.IncompleteReason.Should().BeNull(because: "every step succeeded");
		result.Dependencies.Should().Equal(["CrtBase", "CrtUIv2"], because: "dependencies come from the readback");
		result.Maintainer.Should().Be("Customer", because: "the maintainer is the one the environment assigned");
		result.Editable.Should().BeTrue(because: "InstallType 0 is an editable package");
	}

	[Test]
	[Description("Does not call the dependency manager when no dependencies are requested.")]
	public void Create_ShouldNotSaveDependencies_WhenNoneRequested() {
		// Arrange
		ArrangeReadBack("UsrCalls", 0);

		// Act
		_creator.Create(Request("Calls"));

		// Assert
		_dependencyManager.DidNotReceiveWithAnyArgs().AddDependencies(default, default);
	}

	[Test]
	[Description("Reports a created package with an incomplete reason, instead of throwing, when saving its dependencies fails.")]
	public void Create_ShouldReportIncomplete_WhenDependenciesFailAfterCreation() {
		// Arrange
		ArrangeReadBack("UsrCalls", 0);
		_dependencyManager.AddDependencies(Arg.Any<string>(), Arg.Any<IEnumerable<PackageDependencySpec>>())
			.Throws(new InvalidOperationException("save failed"));

		// Act
		RemotePackageCreateResult result = _creator.Create(Request("Calls", ["CrtBase"]));

		// Assert
		result.PackageName.Should().Be("UsrCalls", because: "the package exists and the caller must learn its name");
		result.IncompleteReason.Should().Contain("dependencies were not applied").And.Contain("save failed",
			because: "the caller must know the package exists without the dependencies it asked for");
	}

	[Test]
	[Description("Creates the package inside the application resolved from application-code via ApplicationPackagesService CreatePackageInApp.")]
	public void Create_ShouldPostToCreatePackageInApp_WhenApplicationCodeIsGiven() {
		// Arrange
		Guid appId = Guid.NewGuid();
		_applicationInfoService.FindApplicationId(_environmentSettings, "UsrApp")
			.Returns(new InstalledAppSummary(appId.ToString(), "UsrApp", "App", null));
		ArrangeReadBack("UsrCalls", 0);

		// Act
		RemotePackageCreateResult result = _creator.Create(Request("Calls", applicationCode: "UsrApp"));

		// Assert
		_createUrl.Should().Be(CreateInAppUrl, because: "an application code routes creation into that application");
		JObject body = JObject.Parse(_createBody);
		Guid.Parse(body["appId"]!.Value<string>()!).Should().Be(appId, because: "the resolved application receives the package");
		body["package"]!["name"]!.Value<string>().Should().Be("UsrCalls", because: "the package payload is nested");
		result.ApplicationCode.Should().Be("UsrApp", because: "the readback names the application");
	}

	[Test]
	[Description("Sends the create request through the non-replayable POST so an expired-session recovery cannot send it twice.")]
	public void Create_ShouldSendTheCreateRequestAsNonReplayable() {
		// Arrange
		ArrangeReadBack("UsrCalls", 0);

		// Act
		_creator.Create(Request("Calls"));

		// Assert
		_applicationClient.Received(1).ExecuteNonReplayablePostRequest(CreateUrl, Arg.Any<string>());
		_applicationClient.DidNotReceive().ExecutePostRequest<BaseResponse>(CreateUrl, Arg.Any<string>());
	}

	[Test]
	[Description("Treats the package as created when the create request fails in transport but the readback finds the UId clio sent.")]
	public void Create_ShouldReportCreated_WhenTransportFailsButPackageExists() {
		// Arrange
		_applicationClient.ExecuteNonReplayablePostRequest(CreateUrl, Arg.Any<string>())
			.Throws(new HttpRequestException("connection reset"));
		ArrangeReadBack("UsrCalls", 0);

		// Act
		RemotePackageCreateResult result = _creator.Create(Request("Calls"));

		// Assert
		result.PackageName.Should().Be("UsrCalls", because: "the server stored the package before the connection dropped");
		result.IncompleteReason.Should().BeNull(because: "the readback confirmed the package");
	}

	[Test]
	[Description("Reports a created package with an incomplete reason when the readback after creation fails, instead of reporting nothing created.")]
	public void Create_ShouldReportIncomplete_WhenReadbackFailsAfterCreation() {
		// Arrange
		ReadBackCall().Returns(new PackagePropertiesResponse { Success = false });

		// Act
		RemotePackageCreateResult result = _creator.Create(Request("Calls"));

		// Assert
		result.PackageName.Should().Be("UsrCalls", because: "the create request succeeded, so the package exists");
		result.IncompleteReason.Should().Contain("reading it back failed",
			because: "the caller must know the package exists although its state could not be read");
		result.InstallType.Should().BeNull(because: "nothing was read back");
		result.Dependencies.Should().BeNull(because: "an empty list would claim that the package has no dependencies");
		result.Description.Should().BeNull(because: "the requested description is not the stored one");
	}

	[Test]
	[Description("Reports a package whose stored InstallType is not 0 as not editable.")]
	public void Create_ShouldReportNotEditable_WhenInstallTypeIsNotZero() {
		// Arrange
		ArrangeReadBack("UsrCalls", 1);

		// Act
		RemotePackageCreateResult result = _creator.Create(Request("Calls"));

		// Assert
		result.Editable.Should().BeFalse(because: "only InstallType 0 can receive design-time changes");
	}


	[Test]
	[Description("Reports an unknown outcome, not a refusal, when both the create request and the check after it fail in transport.")]
	public void Create_ShouldThrowOutcomeUnknown_WhenCreateAndCheckBothFailInTransport() {
		// Arrange
		_applicationClient.ExecuteNonReplayablePostRequest(CreateUrl, Arg.Any<string>())
			.Throws(new HttpRequestException("connection reset"));
		ReadBackCall()
			.Throws(new HttpRequestException("connection reset"));

		// Act
		Action act = () => _creator.Create(Request("Calls"));

		// Assert
		act.Should().Throw<PackageCreationOutcomeUnknownException>(
				because: "the server may have stored the package, so reporting that nothing was created would be false")
			.WithMessage("*list-packages*");
	}

	[TestCaseSource(nameof(FailuresAfterSending))]
	[Description("Reports an unknown outcome when the create request times out or loses its connection and the package is not found, because the environment may still be saving it.")]
	public void Create_ShouldThrowOutcomeUnknown_WhenRequestMayHaveBeenSentAndPackageIsNotFoundYet(Exception failure) {
		// Arrange
		ArrangeCreateFailure(failure);
		ArrangePackageIsAbsent();

		// Act
		Action act = () => _creator.Create(Request("Calls"));

		// Assert
		act.Should().Throw<PackageCreationOutcomeUnknownException>(
				because: "a failure on the client side does not stop the server, so an immediate not-found proves nothing")
			.WithMessage("*may still be creating it*list-packages*");
	}

	[Test]
	[Description("Treats the package as created when the create request times out but the readback finds the UId clio sent.")]
	public void Create_ShouldReportCreated_WhenCreateTimesOutButPackageExists() {
		// Arrange
		ArrangeCreateFailure(new WebException("timed out", WebExceptionStatus.Timeout));
		ArrangeReadBack("UsrCalls", 0);

		// Act
		RemotePackageCreateResult result = _creator.Create(Request("Calls"));

		// Assert
		result.PackageName.Should().Be("UsrCalls", because: "the server finished the request after the client gave up");
		result.IncompleteReason.Should().BeNull(because: "the readback confirmed the package");
	}

	[TestCaseSource(nameof(NeverSentFailures))]
	[Description("Refuses without a readback when the failure proves that the create request never reached the environment.")]
	public void Create_ShouldRefuseWithoutReadBack_WhenRequestWasNeverSent(Exception failure) {
		// Arrange
		ArrangeCreateFailure(failure);

		// Act
		Action act = () => _creator.Create(Request("Calls"));

		// Assert
		act.Should().ThrowExactly<InvalidOperationException>(because: "a request that was never sent created nothing")
			.WithMessage("*never reached*Nothing was created*");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecutePostRequest<PackagePropertiesResponse>(default, default);
	}

	[Test]
	[Description("Reports an unknown outcome when the check after a failed create cannot authenticate.")]
	public void Create_ShouldThrowOutcomeUnknown_WhenReadBackCannotAuthenticate() {
		// Arrange
		ArrangeCreateFailure(new HttpRequestException("connection reset"));
		ReadBackCall().Throws(new InvalidOperationException(
			"Creatio session expired and the automatic re-authentication did not restore it."));

		// Act
		Action act = () => _creator.Create(Request("Calls"));

		// Assert
		act.Should().Throw<PackageCreationOutcomeUnknownException>(
			because: "a check that could not sign in says nothing about the package");
	}

	[TestCase("SecurityException")]
	[TestCase("SqlException")]
	[TestCase(null)]
	[Description("Reports an unknown outcome when the check after a failed create is answered with an error other than not-found.")]
	public void Create_ShouldThrowOutcomeUnknown_WhenReadBackAnswersWithAServerError(string errorCode) {
		// Arrange
		ArrangeCreateFailure(new HttpRequestException("connection reset"));
		ArrangeReadBackError(errorCode);

		// Act
		Action act = () => _creator.Create(Request("Calls"));

		// Assert
		act.Should().Throw<PackageCreationOutcomeUnknownException>(
			because: "only ItemNotFoundException states that the package does not exist");
	}

	[Test]
	[Description("Checks the package instead of refusing when the create request fails with a WebException, which derives from InvalidOperationException.")]
	public void Create_ShouldReadBack_WhenCreateFailsWithAWebException() {
		// Arrange
		ArrangeCreateFailure(new WebException("connection closed", WebExceptionStatus.ConnectionClosed));
		ArrangeReadBack("UsrCalls", 0);

		// Act
		RemotePackageCreateResult result = _creator.Create(Request("Calls"));

		// Assert
		result.PackageName.Should().Be("UsrCalls", because: "a transport failure is not a refusal, whatever its base type");
	}

	[TestCase("")]
	[TestCase("{}")]
	[TestCase("<html><title>504 Gateway Time-out</title></html>")]
	[Description("Reports an unknown outcome when the create answer states no result and the package is not found.")]
	public void Create_ShouldThrowOutcomeUnknown_WhenCreateAnswerStatesNoResult(string answer) {
		// Arrange
		ArrangeCreateAnswer(answer);
		ArrangePackageIsAbsent();

		// Act
		Action act = () => _creator.Create(Request("Calls"));

		// Assert
		act.Should().Throw<PackageCreationOutcomeUnknownException>(
			because: "a gateway can give up while the environment is still saving the package");
	}

	[Test]
	[Description("Refuses when the create request is answered as unauthenticated and the environment answers that the package does not exist.")]
	public void Create_ShouldRefuse_WhenSessionExpiredAndPackageIsAbsent() {
		// Arrange
		ArrangeCreateAnswer("{\"Message\":\"Authentication failed.\",\"StackTrace\":null}");
		ArrangePackageIsAbsent();

		// Act
		Action act = () => _creator.Create(Request("Calls"));

		// Assert
		act.Should().ThrowExactly<InvalidOperationException>(
				because: "the environment finished the request at sign-in and then stated that the package does not exist")
			.WithMessage("*session*Nothing was created*");
	}

	[Test]
	[Description("Bounds the check after a failed create, so an environment that stopped answering cannot hang the call.")]
	public void Create_ShouldBoundTheReadBack_WhenCreateFailed() {
		// Arrange
		ArrangeCreateFailure(new HttpRequestException("connection reset"));
		ArrangePackageIsAbsent();

		// Act
		Action act = () => _creator.Create(Request("Calls"));

		// Assert
		act.Should().Throw<PackageCreationOutcomeUnknownException>(because: "the environment may still be creating the package");
		_applicationClient.Received(1).ExecutePostRequest<PackagePropertiesResponse>(PropertiesUrl, Arg.Any<string>(),
			Arg.Is<int>(timeout => timeout > 0), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("Refuses an unknown application-code before the create request is sent.")]
	public void Create_ShouldRefuseAndCreateNothing_WhenApplicationIsUnknown() {
		// Arrange
		_applicationInfoService.FindApplicationId(_environmentSettings, "NoSuchApp")
			.Throws(new InvalidOperationException("Application 'NoSuchApp' not found."));

		// Act
		Action act = () => _creator.Create(Request("Calls", applicationCode: "NoSuchApp"));

		// Assert
		act.Should().ThrowExactly<InvalidOperationException>(because: "a package cannot be created in an unknown application")
			.WithMessage("*NoSuchApp*not found*");
		_applicationClient.DidNotReceiveWithAnyArgs().ExecuteNonReplayablePostRequest(default, default);
	}

}
