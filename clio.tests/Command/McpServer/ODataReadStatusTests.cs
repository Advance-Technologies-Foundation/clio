using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>APD-21747: what odata-read answers when the client keeps the HTTP status of the read.</summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class ODataReadStatusTests {
	private const string Entity = "UsrGenre";

	private const string ErrorPage =
		"<!DOCTYPE html><html><head><title>Creatio</title></head><body><H1>An error occurred</H1></body></html>";

	private const string RoutingError =
		"{\"Message\":\"No HTTP resource was found.\",\"MessageDetail\":\"No type was found that matches the controller named 'UsrGenre'.\"}";

	private const string NoSuchProperty =
		"{\"error\":{\"code\":\"\",\"message\":\"The query specified in the URI is not valid. Could not find a property named 'X' on type 'Terrasoft.Configuration.OData.UsrGenre'.\"}}";

	private IApplicationClient _client;
	private IStatusPreservingApplicationClient _keeping;
	private ILogger _logger;
	private ODataReadTool _tool;

	[SetUp]
	public void SetUp() {
		_client = Substitute.For<IApplicationClient, IStatusPreservingApplicationClient>();
		_keeping = (IStatusPreservingApplicationClient)_client;
		_logger = Substitute.For<ILogger>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(Arg.Any<string>()).Returns(call => $"http://creatio/{call.Arg<string>()}");
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<IApplicationClient>(Arg.Any<EnvironmentOptions>()).Returns(_client);
		resolver.Resolve<IServiceUrlBuilder>(Arg.Any<EnvironmentOptions>()).Returns(urlBuilder);
		_tool = new ODataReadTool(resolver, new OperationCorrelationIdProvider(), _logger);
	}

	[TestCase("", TestName = "Read_ShouldReportEntityNotFound_When404(no body, .NET)")]
	[TestCase(null, TestName = "Read_ShouldReportEntityNotFound_When404(null body)")]
	[TestCase(ErrorPage, TestName = "Read_ShouldReportEntityNotFound_When404(error page, .NET Framework)")]
	[TestCase(RoutingError, TestName = "Read_ShouldReportEntityNotFound_When404(routing JSON, .NET Framework)")]
	[TestCase("{\"Message\":\"\\ud800\",\"MessageDetail\":\"x\"}", TestName = "Read_ShouldReportEntityNotFound_When404(JSON with a broken surrogate)")]
	[TestCase("not json at all", TestName = "Read_ShouldReportEntityNotFound_When404(plain text)")]
	[Description("A 404 is an entity missing from the OData model whatever its body holds, with the advice to wait and retry and never to compile.")]
	public void Read_ShouldReportEntityNotFound_When404(string body) {
		// Arrange
		Answer(404, body);

		// Act
		ODataReadResponse response = Read();

		// Assert
		response.Success.Should().BeFalse(because: "the site has no such entity set");
		response.ErrorCode.Should().Be("entity-not-found", because: "HTTP 404 names the cause");
		response.StatusCode.Should().Be(404, because: "a caller keys the retry off the status");
		response.Entity.Should().Be(Entity, because: "concurrent reads are told apart by the entity");
		response.Error.Should().ContainAll([Entity, "not in the OData model yet", "not exposed over OData",
			"wait 1-2 minutes and retry", "do not compile"], because: "the agent has to wait for the rebuild, not to check the URL");
		response.Error.Should().NotContainAny(["transport", "session", "No type was found"],
			because: "the cause is known and no server text reaches the transcript");
	}

	[TestCase(401, "", TestName = "Read_ShouldReportAccessDenied_WhenRefused(401, no body)")]
	[TestCase(401, ErrorPage, TestName = "Read_ShouldReportAccessDenied_WhenRefused(401, error page)")]
	[TestCase(403, "", TestName = "Read_ShouldReportAccessDenied_WhenRefused(403, no body)")]
	[TestCase(403, "{\"Message\":\"private marker\"}", TestName = "Read_ShouldReportAccessDenied_WhenRefused(403, JSON)")]
	[Description("A 401 or 403 is an access problem, although a site answers it with the same body as a missing entity.")]
	public void Read_ShouldReportAccessDenied_WhenRefused(int status, string body) {
		// Arrange
		Answer(status, body);

		// Act
		ODataReadResponse response = Read();

		// Assert
		response.ErrorCode.Should().Be("access-denied", because: $"HTTP {status} is a refusal");
		response.StatusCode.Should().Be(status, because: "the status tells a missing sign-in from a missing permission");
		response.Error.Should().Contain("access problem", because: "the agent has to check the credentials and permissions");
		response.Error.Should().NotContainAny([CreatioResponseError.UnregisteredEntityHint, "private marker"],
			because: "waiting does not help, and no server text reaches the transcript");
	}

	[Test]
	[Description("A server error without a body names its status and is not described as a connection failure.")]
	public void Read_ShouldNameTheStatus_WhenAServerErrorHasNoBody() {
		// Arrange
		Answer(503, "");

		// Act
		ODataReadResponse response = Read();

		// Assert
		response.ErrorCode.Should().Be("transport", because: "no OData response came back");
		response.StatusCode.Should().Be(503, because: "the site did answer, with this status");
		response.Error.Should().Contain("HTTP 503", because: "the status is the whole diagnosis");
		response.Error.Should().NotContain("DNS", because: "the site answered, so the connection is fine");
	}

	[Test]
	[Description("The failure status the transport kept wins over the one the error page states in its title.")]
	public void Read_ShouldPreferTheTransportStatus_WhenThePageStatesAnother() {
		// Arrange
		Answer(502, "<!DOCTYPE html><html><head><title>404 - File or directory not found.</title></head></html>");

		// Act
		ODataReadResponse response = Read();

		// Assert
		response.StatusCode.Should().Be(502, because: "the transport status is the fact, the title is only a fallback");
		response.ErrorCode.Should().Be("transport", because: "a gateway failure says nothing about the entity");
		response.Error.Should().Contain("HTTP 502 error page", because: "the message names the status the site answered with");
	}

	[TestCase(404, "entity-not-found", TestName = "Read_ShouldUseTheTitleStatus_WhenThePageHidesItBehind200(404)")]
	[TestCase(401, "access-denied", TestName = "Read_ShouldUseTheTitleStatus_WhenThePageHidesItBehind200(401)")]
	[TestCase(403, "access-denied", TestName = "Read_ShouldUseTheTitleStatus_WhenThePageHidesItBehind200(403)")]
	[Description("An error page served with HTTP 200 is classified by the status its title states.")]
	public void Read_ShouldUseTheTitleStatus_WhenThePageHidesItBehind200(int titleStatus, string expectedCode) {
		// Arrange
		Answer(200, $"<!DOCTYPE html><html><head><title>{titleStatus} - Error</title></head></html>");

		// Act
		ODataReadResponse response = Read();

		// Assert
		response.ErrorCode.Should().Be(expectedCode, because: "the title is the only place that names the failure");
		response.StatusCode.Should().Be(titleStatus, because: "a success status never describes a failure");
	}

	[Test]
	[Description("A success status without a body is a failed read that does not carry the success status.")]
	public void Read_ShouldFail_When204HasNoBody() {
		// Arrange
		Answer(204, "");

		// Act
		ODataReadResponse response = Read();

		// Assert
		response.ErrorCode.Should().Be("transport", because: "no OData response came back");
		response.StatusCode.Should().BeNull(because: "status-code names a failure status only");
		response.Error.Should().Contain("HTTP 204 and no body", because: "that is all the site answered");
	}

	[Test]
	[Description("A rejected query keeps its classification and now also carries its HTTP status.")]
	public void Read_ShouldKeepInvalidQuery_WhenThe400BodyNamesTheCause() {
		// Arrange
		Answer(400, NoSuchProperty);

		// Act
		ODataReadResponse response = Read();

		// Assert
		response.ErrorCode.Should().Be("invalid-query", because: "a 400 is classified by its body");
		response.StatusCode.Should().Be(400, because: "a known failure status is reported");
	}

	[Test]
	[Description("A successful read sends one GET with the 30 s timeout and carries neither a status nor an error code.")]
	public void Read_ShouldSucceed_When200() {
		// Arrange
		Answer(200, "{\"@odata.context\":\"http://creatio/odata/$metadata#UsrGenre\",\"value\":[{\"Id\":\"1\"}]}");

		// Act
		ODataReadResponse response = Read();

		// Assert
		response.Success.Should().BeTrue(because: "the site returned the entity set");
		response.StatusCode.Should().BeNull(because: "status-code describes a failure only");
		response.ErrorCode.Should().BeNull(because: "a success has no failure class");
		// because: the switch to the status-keeping GET must not change the timeout, the single attempt or the replay rule
		_keeping.Received(1).SendKeepingStatus(SiteRequestVerb.Get, "http://creatio/odata/UsrGenre?$top=25", null, 30_000, 1, 1, true);
	}

	[Test]
	[Description("The server's text of a 404 routing error goes to the debug channel only.")]
	public void Read_ShouldWriteTheServerTextToDebug_WhenThe404HasJson() {
		// Arrange
		Answer(404, RoutingError);

		// Act
		ODataReadResponse response = Read();

		// Assert
		response.Error.Should().NotContain("No type was found", because: "server text never reaches the transcript");
		// because: the debug channel is the only one allowed to carry the server's wording
		_logger.Received(1).WriteDebug(Arg.Is<string>(line =>
			line.Contains(response.CorrelationId) && line.Contains("No type was found")));
	}

	private static readonly TestCaseData[] NoAnswerFaults = [
		new TestCaseData(new AggregateException(new TaskCanceledException("A task was canceled.")))
			.SetName("Read_ShouldReportTransport_WhenTheSiteDoesNotAnswer(timeout)"),
		new TestCaseData(new AggregateException(new HttpRequestException("Connection refused (private-host:80)",
				new SocketException((int)SocketError.ConnectionRefused))))
			.SetName("Read_ShouldReportTransport_WhenTheSiteDoesNotAnswer(refused connection)"),
		new TestCaseData(new AggregateException(new HttpRequestException("Connection refused (private-host-401:443)",
				new SocketException((int)SocketError.ConnectionRefused))))
			.SetName("Read_ShouldReportTransport_WhenTheSiteDoesNotAnswer(refused connection, 401 in the host name)"),
		new TestCaseData(new WebException("private-host", new SocketException((int)SocketError.HostNotFound),
				WebExceptionStatus.ConnectFailure, null))
			.SetName("Read_ShouldReportTransport_WhenTheSiteDoesNotAnswer(unknown host)")
	];

	[TestCaseSource(nameof(NoAnswerFaults))]
	[Description("A request that got no answer stays a transport problem, although the status-keeping GET throws for it instead of returning an empty body.")]
	public void Read_ShouldReportTransport_WhenTheSiteDoesNotAnswer(Exception fault) {
		// Arrange
		_keeping.SendKeepingStatus(default, default, default, default, default, default, default).ThrowsForAnyArgs(fault);

		// Act
		ODataReadResponse response = Read();

		// Assert
		response.ErrorCode.Should().Be("transport", because: "nobody answered");
		response.StatusCode.Should().BeNull(because: "there was no HTTP answer");
		response.Entity.Should().Be(Entity, because: "every failure after validation names the entity");
		response.Error.Should().StartWith("Creatio did not answer this OData read",
			because: "the agent has to check that the site is reachable");
		response.Error.Should().NotContain("private-host", because: "the fault text can name an internal host");
	}

	private static readonly TestCaseData[] RejectedSignIns = [
		new TestCaseData(new UnauthorizedAccessException("Unauthorized private-user for http://private-host"))
			.SetName("Read_ShouldReportAccessDenied_WhenTheSignInIsRejected(wrong credentials)"),
		new TestCaseData(new UnauthorizedAccessException("Unauthorized private-user for https://ssl.private-host"))
			.SetName("Read_ShouldReportAccessDenied_WhenTheSignInIsRejected(wrong credentials, ssl in the host name)"),
		new TestCaseData(new HttpRequestException("The authentication endpoint returned HTTP 403 private-reason."))
			.SetName("Read_ShouldReportAccessDenied_WhenTheSignInIsRejected(sign-in answered 403)"),
		new TestCaseData(new HttpRequestException("private-reason", null, HttpStatusCode.Unauthorized))
			.SetName("Read_ShouldReportAccessDenied_WhenTheSignInIsRejected(typed status 401)"),
		new TestCaseData(new InvalidOperationException("Authentication failed for private-user"))
			.SetName("Read_ShouldReportAccessDenied_WhenTheSignInIsRejected(not an HTTP fault)")
	];

	[TestCaseSource(nameof(RejectedSignIns))]
	[Description("A rejected sign-in is an access problem and its message does not repeat the user name or the URL.")]
	public void Read_ShouldReportAccessDenied_WhenTheSignInIsRejected(Exception fault) {
		// Arrange
		_keeping.SendKeepingStatus(default, default, default, default, default, default, default)
			.ThrowsForAnyArgs(new AggregateException(fault));

		// Act
		ODataReadResponse response = Read();

		// Assert
		response.ErrorCode.Should().Be("access-denied", because: "the site rejected the credentials");
		response.StatusCode.Should().BeNull(because: "the read got no HTTP answer");
		response.Entity.Should().Be(Entity, because: "every failure after validation names the entity");
		response.Error.Should().Contain("refused the sign-in", because: "the read itself was never sent");
		response.Error.Should().NotContain("private-", because: "the message is clio's own");
	}

	[TestCase("The authentication endpoint returned HTTP 503 private-reason.", "answered with HTTP 503",
		TestName = "Read_ShouldNotRepeatTheFaultText_WhenAnHttpFaultQuotesTheSite(sign-in answered 503)")]
	[TestCase("Received an invalid status line: 'private-bytes'.", "failed before a usable HTTP answer",
		TestName = "Read_ShouldNotRepeatTheFaultText_WhenAnHttpFaultQuotesTheSite(not an HTTP service)")]
	[Description("An HTTP fault that can quote the site is reported in clio's own words, and its text goes to the debug channel.")]
	public void Read_ShouldNotRepeatTheFaultText_WhenAnHttpFaultQuotesTheSite(string message, string expected) {
		// Arrange
		_keeping.SendKeepingStatus(default, default, default, default, default, default, default)
			.ThrowsForAnyArgs(new AggregateException(new HttpRequestException(message)));

		// Act
		ODataReadResponse response = Read();

		// Assert
		response.ErrorCode.Should().Be("transport", because: "the read got no OData answer");
		response.StatusCode.Should().BeNull(because: "the read itself was not answered");
		response.Error.Should().Contain(expected, because: "the message says how far the request got");
		response.Error.Should().NotContain("private-", because: "the fault text can quote the site");
		// because: the fault text is kept where the site's wording is allowed
		_logger.Received(1).WriteDebug(Arg.Is<string>(line => line.Contains("private-")));
	}

	private static readonly TestCaseData[] LocalFaults = [
		new TestCaseData(new InvalidOperationException("clio could not build the request"))
			.SetName("Read_ShouldReportTheInnerMessage_WhenTheFaultIsNotAboutTheRequest(invalid operation)"),
		new TestCaseData(new UnauthorizedAccessException("OAuth token file has permissions wider than owner-only access."))
			.SetName("Read_ShouldReportTheInnerMessage_WhenTheFaultIsNotAboutTheRequest(local token file)")
	];

	[TestCaseSource(nameof(LocalFaults))]
	[Description("A fault that is not about the request keeps its own text instead of the task wrapper's.")]
	public void Read_ShouldReportTheInnerMessage_WhenTheFaultIsNotAboutTheRequest(Exception fault) {
		// Arrange
		_keeping.SendKeepingStatus(default, default, default, default, default, default, default)
			.ThrowsForAnyArgs(new AggregateException(fault));

		// Act
		ODataReadResponse response = Read();

		// Assert
		response.ErrorCode.Should().Be("transport", because: "the read got no OData answer");
		response.Error.Should().Be(fault.Message,
			because: "'One or more errors occurred' would hide the cause");
	}

	private void Answer(int status, string body) =>
		_keeping.SendKeepingStatus(default, default, default, default, default, default, default)
			.ReturnsForAnyArgs(new SiteHttpResponse(status, body));

	private ODataReadResponse Read() =>
		_tool.Read(new ODataReadArgs { EnvironmentName = "dev", Entity = Entity });
}
