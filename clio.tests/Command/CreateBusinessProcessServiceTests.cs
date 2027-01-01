using Clio.Tests.Command.McpServer;
using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using Clio.Command;
using Clio.Command.ProcessModel;
using Clio.Common;
using Clio.Tests.Command.ProcessModel;
using Clio.UserEnvironment;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>
/// HTTP-layer tests for <see cref="CreateBusinessProcessService"/>: the wrapped <c>{"request":…}</c> body, the
/// resolved BuildProcess route, and every response branch (success / server-failure / unexpected shape). The
/// command tests substitute the service, so this is the only coverage of the actual clio→server contract.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class CreateBusinessProcessServiceTests {

	private const string Env = "sandbox";
	private const string BuildUrl = "http://sandbox/0/rest/ProcessDesignService/BuildProcess";
	private const string SampleDescriptor =
		"{\"name\":\"UsrSampleProcess\",\"packageName\":\"Custom\",\"elements\":[],\"flows\":[]}";

	private static CreateBusinessProcessService CreateService(IApplicationClient client, out EnvironmentSettings env,
			IProcessPageFactsChecker pageButtonChecker) {
		env = new EnvironmentSettings { Uri = "http://sandbox", Login = "Supervisor", Password = "Supervisor" };
		ISettingsRepository settings = Substitute.For<ISettingsRepository>();
		settings.FindEnvironment(Env).Returns(env);
		IApplicationClientFactory factory = Substitute.For<IApplicationClientFactory>();
		factory.CreateEnvironmentClient(env).Returns(client);
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(ServiceUrlBuilder.KnownRoute.BuildProcess, env).Returns(BuildUrl);
		return new CreateBusinessProcessService(TargetEnvironments.Registered(settings), factory, urlBuilder, pageButtonChecker,
			Substitute.For<ILogger>());
	}

	[Test]
	[Description("A refused button name STOPS the build: nothing is posted. The check exists because the server accepts an invented name and the failure only appears at run time, so letting the request through after refusing it would defeat the whole point.")]
	public void BuildProcess_ShouldNotPost_WhenAButtonNameIsRefused() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		IProcessPageFactsChecker checker = Substitute.For<IProcessPageFactsChecker>();
		checker.CheckPreconfiguredPages(Env, Arg.Any<JsonNode>())
			.Returns(new ProcessPageCheckResult("Page 'X' has no button named 'Ghost'.", []));
		CreateBusinessProcessService service = CreateService(client, out EnvironmentSettings _, checker);

		// Act
		Action act = () => service.BuildProcess(Env, new CreateBusinessProcessRequest(SampleDescriptor));

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*no button named 'Ghost'*");
		client.DidNotReceive().ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>());
	}

	[Test]
	[Description("ENG-103085: a filter nested inside a readData block STOPS the build before anything is posted - the server would drop it silently and every run would read the first record - and the refusal points to the element-level filter.")]
	public void BuildProcess_ShouldNotPost_WhenABlockCarriesAKeyTheServerWouldDrop() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		CreateBusinessProcessService service = CreateService(client, out EnvironmentSettings _);
		const string descriptor = "{\"name\":\"UsrP\",\"elements\":[{\"name\":\"Read1\",\"type\":\"readData\","
			+ "\"readData\":{\"source\":\"Contact\",\"filter\":{\"object\":\"Contact\"}}}],\"flows\":[]}";

		// Act
		Action act = () => service.BuildProcess(Env, new CreateBusinessProcessRequest(descriptor));

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*'readData.filter'*ELEMENT-level 'filter'*",
			because: "the refusal names the misplaced key and where it belongs");
		client.DidNotReceive().ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>());
	}

	private static CreateBusinessProcessService CreateService(IApplicationClient client,
			out EnvironmentSettings env) {
		env = new EnvironmentSettings { Uri = "http://sandbox", Login = "Supervisor", Password = "Supervisor" };
		ISettingsRepository settings = Substitute.For<ISettingsRepository>();
		settings.FindEnvironment(Env).Returns(env);
		IApplicationClientFactory factory = Substitute.For<IApplicationClientFactory>();
		factory.CreateEnvironmentClient(env).Returns(client);
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(ServiceUrlBuilder.KnownRoute.BuildProcess, env).Returns(BuildUrl);
		return new CreateBusinessProcessService(TargetEnvironments.Registered(settings), factory, urlBuilder, Substitute.For<IProcessPageFactsChecker>(), Substitute.For<ILogger>());
	}

	[TestCase(200, "{\"BuildProcessResult\":{\"success\":false,\"errorMessage\":\"Element 'Start1' has no outgoing flow\"}}",
		"Element 'Start1' has no outgoing flow", "json",
		TestName = "BuildProcess_ShouldRecordTheSiteAnswer_WhenTheServerRefusesTheBuild")]
	[TestCase(500, "<html><title>500 - Internal server error.</title></html>", null, "html",
		TestName = "BuildProcess_ShouldRecordTheSiteAnswer_WhenTheAnswerIsAnHtmlPage")]
	[TestCase(502, "", null, "empty", TestName = "BuildProcess_ShouldRecordTheSiteAnswer_WhenTheAnswerIsEmpty")]
	[Description("A refused build records the site's own answer: its status and, from the wrapped envelope, its message")]
	public void BuildProcess_ShouldRecordTheSiteAnswer(int status, string body, string message, string kind) {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient, IStatusPreservingApplicationClient>();
		((IStatusPreservingApplicationClient)client)
			.SendKeepingStatus(default, default, default, default, default, default, default)
			.ReturnsForAnyArgs(new SiteHttpResponse(status, body));
		CreateBusinessProcessService service = CreateService(client, out _);
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin();

		// Act
		Action act = () => service.BuildProcess(Env, new CreateBusinessProcessRequest(SampleDescriptor));

		// Assert
		act.Should().Throw<InvalidOperationException>();
		capture.Last.Should().BeEquivalentTo(new SiteResponse(status, message, null, kind));
	}

	[TestCase(413, "<html>Request Entity Too Large</html>", true, true,
		TestName = "BuildProcess_ShouldProveNotCreated_WhenTheDeclaredBuildIsRefusedWithoutProcessing")]
	[TestCase(414, "", true, true, TestName = "BuildProcess_ShouldProveNotCreated_WhenA414RefusesTheDeclaredBuild")]
	[TestCase(413, "<html>Request Entity Too Large</html>", false, false,
		TestName = "BuildProcess_ShouldNotProve_WhenTheCaptureIsNotDeclared")]
	[Description("BuildProcess is create-business-process's one write: a refusal without processing says NOT created and, in the declared capture, proves it")]
	public void BuildProcess_ShouldSayNotCreated_WhenRefusedWithoutProcessing(int status, string body, bool declared,
		bool proves) {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient, IStatusPreservingApplicationClient>();
		((IStatusPreservingApplicationClient)client)
			.SendKeepingStatus(default, default, default, default, default, default, default)
			.ReturnsForAnyArgs(new SiteHttpResponse(status, body));
		CreateBusinessProcessService service = CreateService(client, out _);
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin(soleWriteCall: declared);

		// Act
		Action act = () => service.BuildProcess(Env, new CreateBusinessProcessRequest(SampleDescriptor));

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage(
			$"The environment refused BuildProcess without processing it (HTTP {status}), so the process was NOT created.*",
			because: "the status proves BuildProcess did not run, so the result must not read as unknown");
		capture.LastProvesNothingApplied.Should().Be(proves);
	}

	[TestCase(403, "<html>Forbidden</html>", TestName = "BuildProcess_ShouldNotSayNotCreated_WhenA403PageAnswers")]
	[TestCase(401, "", TestName = "BuildProcess_ShouldNotSayNotCreated_WhenAnEmpty401Answers")]
	[TestCase(401, "{\"Message\":\"Authentication failed.\",\"StackTrace\":null,\"ExceptionType\":\"System.Security.Authentication.AuthenticationException\"}", TestName = "BuildProcess_ShouldNotSayNotCreated_WhenTheAuthenticationEnvelopeAnswers")]
	[Description("A 403 can follow a backend that ran, and a 401 answers creatio.client's hidden second send: neither proves BuildProcess did not run")]
	public void BuildProcess_ShouldNotSayNotCreated_WhenTheStatusProvesNothing(int status, string body) {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient, IStatusPreservingApplicationClient>();
		((IStatusPreservingApplicationClient)client)
			.SendKeepingStatus(default, default, default, default, default, default, default)
			.ReturnsForAnyArgs(new SiteHttpResponse(status, body));
		CreateBusinessProcessService service = CreateService(client, out _);
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin(soleWriteCall: true);

		// Act
		Action act = () => service.BuildProcess(Env, new CreateBusinessProcessRequest(SampleDescriptor));

		// Assert
		act.Should().Throw<InvalidOperationException>().Where(exception => !exception.Message.Contains("NOT created"),
			because: "such an answer can follow a process that was saved");
		capture.LastProvesNothingApplied.Should().BeFalse();
	}

	[Test]
	[Description("A 403 that carries BuildProcess's own envelope is read as that envelope, never as proof of no write")]
	public void BuildProcess_ShouldReadTheEnvelope_WhenA403CarriesIt() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient, IStatusPreservingApplicationClient>();
		((IStatusPreservingApplicationClient)client)
			.SendKeepingStatus(default, default, default, default, default, default, default)
			.ReturnsForAnyArgs(new SiteHttpResponse(403,
				"{\"BuildProcessResult\":{\"success\":false,\"errorMessage\":\"No rights to the package\"}}"));
		CreateBusinessProcessService service = CreateService(client, out _);
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin(soleWriteCall: true);

		// Act
		Action act = () => service.BuildProcess(Env, new CreateBusinessProcessRequest(SampleDescriptor));

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("No rights to the package*");
		capture.LastProvesNothingApplied.Should().BeFalse(
			because: "the application wrote that envelope, so it may have saved part of the process first");
	}

	private const string ExpandedConditionRefusal =
		"The condition on the flow from 'ReadOrder' to 'RestoreOrderDetails', after expanding its parameter names "
		+ "is 2244 characters long, over the 2048 allowed for stored process text. Nothing was saved.";

	[TestCase("{\"BuildProcessResult\":{\"success\":false,\"outcome\":\"refused\",\"errorMessage\":\"" + ExpandedConditionRefusal + "\"}}",
		true, true, TestName = "BuildProcess_ShouldProveNotCreated_WhenTheBuilderRefusedBeforeTheSave")]
	[TestCase("{\"BuildProcessResult\":{\"success\":false,\"outcome\":\"failed-rolled-back\","
		+ "\"errorMessage\":\"Saving process 'UsrP' failed without a platform error; the draft has been rolled back.\"}}",
		true, true, TestName = "BuildProcess_ShouldProveNotCreated_WhenTheFailedSaveLeftNoRow")]
	[TestCase("{\"BuildProcessResult\":{\"success\":false,\"errorCode\":\"signal-throw-confirmation-required\","
		+ "\"errorMessage\":\"This write adds a throw of the signal 'UsrX'. Nothing was saved.\"}}",
		true, true, TestName = "BuildProcess_ShouldProveNotCreated_WhenTheBuilderAsksForSignalThrowConsent")]
	[TestCase("{\"BuildProcessResult\":{\"success\":false,\"errorCode\":\"running-instances-confirmation-required\","
		+ "\"errorMessage\":\"This write removes the wait 'W'. Ask the user.\"}}",
		true, true, TestName = "BuildProcess_ShouldProveNotCreated_WhenTheBuilderAsksForRunningInstancesConsent")]
	[TestCase("{\"BuildProcessResult\":{\"success\":false,\"errorCode\":\"signal-throw-confirmation-required\",\"outcome\":\"refused\","
		+ "\"errorMessage\":\"This write adds a throw of the signal 'UsrX'. Nothing was saved.\"}}",
		true, true, TestName = "BuildProcess_ShouldAdviseAsking_WhenAConsentRefusalAlsoCarriesAnOutcome")]
	[TestCase("{\"BuildProcessResult\":{\"success\":false,\"outcome\":\"failed-leftover\","
		+ "\"errorMessage\":\"An after-save handler failed. Nothing was left behind.\"}}",
		true, false, TestName = "BuildProcess_ShouldNotProve_WhenTheProcessIsStoredWhateverTheMessageSays")]
	[TestCase("{\"BuildProcessResult\":{\"success\":false,\"outcome\":\"unknown\","
		+ "\"errorMessage\":\"The save failed. Nothing was left behind.\"}}",
		true, false, TestName = "BuildProcess_ShouldNotProve_WhenTheBuilderCouldNotReadWhatIsLeft")]
	[TestCase("{\"BuildProcessResult\":{\"success\":false,\"outcome\":\"partly-saved\","
		+ "\"errorMessage\":\"The save failed. Nothing was saved.\"}}",
		true, false, TestName = "BuildProcess_ShouldNotProve_WhenTheOutcomeIsAWordClioDoesNotKnow")]
	[TestCase("{\"BuildProcessResult\":{\"success\":false,\"errorMessage\":\"" + ExpandedConditionRefusal + "\"}}",
		true, false, TestName = "BuildProcess_ShouldNotProve_WhenTheAnswerCarriesNoOutcome")]
	[TestCase("{\"BuildProcessResult\":{\"success\":false,\"outcome\":\"created\",\"schemaUId\":\"5c58c4c4-134b-4744-9c67-96d9c69c9d55\","
		+ "\"errorMessage\":\"Process 'UsrP' WAS created, but switching process tracing on failed.\"}}",
		true, false, TestName = "BuildProcess_ShouldNotProve_WhenAStepAfterTheSaveFailed")]
	[TestCase("{\"BuildProcessResult\":{\"success\":false,\"outcome\":\"refused\",\"schemaUId\":\"5c58c4c4-134b-4744-9c67-96d9c69c9d55\","
		+ "\"errorMessage\":\"Nothing was saved.\"}}",
		true, false, TestName = "BuildProcess_ShouldNotProve_WhenTheAnswerNamesASavedSchema")]
	[TestCase("{\"BuildProcessResult\":{\"success\":false,\"errorCode\":\"layout-change-required\","
		+ "\"errorMessage\":\"The layout would change. Send it again.\"}}",
		true, false, TestName = "BuildProcess_ShouldNotProve_WhenTheCodeIsNotAPreSaveQuestion")]
	[TestCase("{\"BuildProcessResult\":{\"success\":false,\"outcome\":\"refused\",\"errorMessage\":\"" + ExpandedConditionRefusal + "\"}}",
		false, false, TestName = "BuildProcess_ShouldNotProve_WhenTheCaptureIsNotDeclared")]
	[Description("Only the builder's outcome proves that a failed build applied nothing: 'refused' (no save was attempted) "
		+ "or 'failed-rolled-back' (it read the database after the failed save and found no row), in the answer to the declared "
		+ "sole write. The message never decides, and a consent refusal, given only before a save, advises asking the user.")]
	public void BuildProcess_ShouldProveNothingApplied_OnlyWhenTheOutcomeSaysSo(string body, bool declared,
		bool proves) {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient, IStatusPreservingApplicationClient>();
		((IStatusPreservingApplicationClient)client)
			.SendKeepingStatus(default, default, default, default, default, default, default)
			.ReturnsForAnyArgs(new SiteHttpResponse(200, body));
		CreateBusinessProcessService service = CreateService(client, out _);
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin(soleWriteCall: declared);

		// Act
		Action act = () => service.BuildProcess(Env, new CreateBusinessProcessRequest(SampleDescriptor));

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "the build failed");
		capture.Last.Should().NotBeNull(because: "the refusal is the site's answer");
		capture.LastProvesNothingApplied.Should().Be(proves,
			because: "only an outcome that says nothing is stored, answered to the one write, proves it");
		capture.LastDiagnostic.SideEffect.Should().Be(proves ? "none" : "unknown",
			because: "the diagnostic says what the recorded answer proves");
		if (proves) {
			capture.LastDiagnostic.RetryAdvice.Should().Be(body.Contains("-confirmation-required", StringComparison.Ordinal)
					? DataWriteDiagnostic.ConfirmationRequiredAdvice
					: DataWriteDiagnostic.ApplicationLeftNothingAdvice,
				because: "a consent refusal is a question for the user; any other is the application's own refusal");
		}
	}

	[Test]
	[Description("APD-21126: an answer clio got only after sending the build again proves nothing, whatever it says.")]
	public void BuildProcess_ShouldNotProveNothingLeftBehind_WhenClioSentTheBuildAgain() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient, IStatusPreservingApplicationClient>();
		((IStatusPreservingApplicationClient)client)
			.SendKeepingStatus(default, default, default, default, default, default, default)
			.ReturnsForAnyArgs(new SiteHttpResponse(200,
				"{\"BuildProcessResult\":{\"success\":false,\"outcome\":\"refused\",\"errorMessage\":\"" + ExpandedConditionRefusal
				+ "\"}}")
				{ Resent = true });
		CreateBusinessProcessService service = CreateService(client, out _);
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin(soleWriteCall: true);

		// Act
		Action act = () => service.BuildProcess(Env, new CreateBusinessProcessRequest(SampleDescriptor));

		// Assert
		act.Should().Throw<InvalidOperationException>();
		capture.LastProvesNothingApplied.Should().BeFalse(
			because: "the first send may have created the process before the second was refused");
	}

	[Test]
	[Description("A successful build records nothing")]
	public void BuildProcess_ShouldRecordNothing_WhenTheBuildSucceeds() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient, IStatusPreservingApplicationClient>();
		((IStatusPreservingApplicationClient)client)
			.SendKeepingStatus(default, default, default, default, default, default, default)
			.ReturnsForAnyArgs(new SiteHttpResponse(200,
				"{\"BuildProcessResult\":{\"success\":true,\"schemaName\":\"UsrP\",\"schemaUId\":\"5c58c4c4-134b-4744-9c67-96d9c69c9d55\"}}"));
		CreateBusinessProcessService service = CreateService(client, out _);
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin();

		// Act
		service.BuildProcess(Env, new CreateBusinessProcessRequest(SampleDescriptor));

		// Assert
		capture.Last.Should().BeNull();
	}

	[Test]
	[Description("Reads the server's warnings[] off a SUCCESSFUL build. The create side shipped this member with no test at all while the modify side had four, which is the asymmetry a review found: an undeclared or misspelled member deserializes to null with nothing red anywhere, so the channel would look plumbed and carry nothing. The classes it carries are connection notices and pre-configured-page sync notices - NOT the two formula cases the doc used to name, which went with the package's own validator.")]
	public void BuildProcess_ShouldReadWarnings_WhenServerReportsThemOnASuccessfulBuild() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(BuildUrl, Arg.Any<string>()).Returns(
			"{\"BuildProcessResult\":{\"success\":true,\"schemaName\":\"UsrSampleProcess\","
			+ "\"schemaUId\":\"5c58c4c4-134b-4744-9c67-96d9c69c9d55\","
			+ "\"warnings\":[\"Connection 'OmniChat' is not registered\"]}}");
		CreateBusinessProcessService service = CreateService(client, out _);

		// Act
		CreateBusinessProcessResult result = service.BuildProcess(Env,
			new CreateBusinessProcessRequest(SampleDescriptor, "MyApp"));

		// Assert
		result.Warnings.Should().ContainSingle(
			because: "a caveat the server raised about a build that SUCCEEDED must reach the caller - dropping "
				+ "it leaves code that looks like it warned and did not");
		result.Warnings[0].Should().Contain("OmniChat",
			because: "the warning names WHICH connection is affected, which is the only actionable part of it");
	}

	[Test]
	[Description("Leaves Warnings null when the server reports none, so an absent list cannot be mistaken for an empty-but-present one by a caller that enumerates it - and so the case of a server predating the member behaves the same way.")]
	public void BuildProcess_ShouldLeaveWarningsNull_WhenServerReportsNone() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(BuildUrl, Arg.Any<string>()).Returns(
			"{\"BuildProcessResult\":{\"success\":true,\"schemaName\":\"UsrSampleProcess\","
			+ "\"schemaUId\":\"5c58c4c4-134b-4744-9c67-96d9c69c9d55\"}}");
		CreateBusinessProcessService service = CreateService(client, out _);

		// Act
		CreateBusinessProcessResult result = service.BuildProcess(Env,
			new CreateBusinessProcessRequest(SampleDescriptor, "MyApp"));

		// Assert
		result.Warnings.Should().BeNull(
			because: "nothing was reported, and an empty list would tell a caller the server answered the "
				+ "question when it did not");
	}

	[Test]
	[Description("Passes a declared Collection item shape through to the server untouched: parameters[].itemProperties, a lookup item's referenceSchema and a nested collection's own itemProperties reach the posted request exactly as sent. clio has no write DTO for parameters, so this pins that nothing on the way drops or reshapes the member the server builds the items from.")]
	public void BuildProcess_ShouldPassTheDeclaredItemShapeThrough_Unchanged() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		string posted = null;
		client.ExecutePostRequest(BuildUrl, Arg.Do<string>(body => posted = body)).Returns(
			"{\"BuildProcessResult\":{\"success\":true,\"schemaName\":\"UsrSampleProcess\",\"schemaUId\":\"5c58c4c4-134b-4744-9c67-96d9c69c9d55\"}}");
		CreateBusinessProcessService service = CreateService(client, out _);
		const string itemProperties = "[{\"name\":\"Contact\",\"type\":\"Lookup\",\"referenceSchema\":\"Contact\"},"
			+ "{\"name\":\"Parts\",\"type\":\"Collection\",\"itemProperties\":[{\"name\":\"Text\",\"type\":\"Text\"}]}]";
		string descriptor = "{\"name\":\"UsrSampleProcess\",\"packageName\":\"Custom\",\"elements\":[],\"flows\":[],"
			+ "\"parameters\":[{\"name\":\"Rows\",\"type\":\"Collection\",\"itemProperties\":" + itemProperties + "}]}";

		// Act
		service.BuildProcess(Env, new CreateBusinessProcessRequest(descriptor));

		// Assert
		posted.Should().NotBeNull(because: "the build is posted");
		JsonNode sent = JsonNode.Parse(posted)!["request"]!["parameters"]![0]!["itemProperties"];
		JsonNode.DeepEquals(sent, JsonNode.Parse(itemProperties)).Should().BeTrue(
			because: "the item shape the server builds from must arrive as sent; what was posted: {0}", posted);
	}

	[Test]
	[Description("Posts an empty timerWait block - the read-back of a timer with no wait of its own - to the server as an empty object, never dropped or turned into null: a missing block is a refusal on create, and the server is the side that decides what an empty one means.")]
	public void BuildProcess_ShouldPassAnEmptyTimerWaitBlockThrough_AsAnEmptyObject() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		string posted = null;
		client.ExecutePostRequest(BuildUrl, Arg.Do<string>(body => posted = body)).Returns(
			"{\"BuildProcessResult\":{\"success\":true,\"schemaName\":\"UsrSampleProcess\",\"schemaUId\":\"5c58c4c4-134b-4744-9c67-96d9c69c9d55\"}}");
		CreateBusinessProcessService service = CreateService(client, out _);
		const string descriptor = "{\"name\":\"UsrSampleProcess\",\"packageName\":\"Custom\",\"elements\":["
			+ "{\"name\":\"Wait1\",\"type\":\"timerWait\",\"timerWait\":{}}],\"flows\":[],\"parameters\":[]}";

		// Act
		service.BuildProcess(Env, new CreateBusinessProcessRequest(descriptor));

		// Assert
		posted.Should().NotBeNull(because: "an empty timerWait block is not refused before sending");
		JsonNode block = JsonNode.Parse(posted)!["request"]!["elements"]![0]!["timerWait"];
		block.Should().BeOfType<JsonObject>(because: "the block arrives as an object, not as null; what was posted: {0}",
			posted);
		block!.AsObject().Count.Should().Be(0, because: "the block arrives empty, with nothing added to it");
	}

	[Test]
	[Description("Posts the descriptor wrapped under 'request' to the resolved BuildProcess route (with the package override applied) and returns the created schema identity on success.")]
	public void BuildProcess_ShouldPostWrappedRequestToBuildRoute_AndReturnResult_OnSuccess() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(BuildUrl, Arg.Any<string>()).Returns(
			"{\"BuildProcessResult\":{\"success\":true,\"schemaName\":\"UsrSampleProcess\",\"schemaUId\":\"5c58c4c4-134b-4744-9c67-96d9c69c9d55\"}}");
		CreateBusinessProcessService service = CreateService(client, out _);

		// Act
		CreateBusinessProcessResult result = service.BuildProcess(Env,
			new CreateBusinessProcessRequest(SampleDescriptor, "MyApp"));

		// Assert
		result.SchemaName.Should().Be("UsrSampleProcess", because: "the schema name is read from the server result");
		result.SchemaUId.Should().Be("5c58c4c4-134b-4744-9c67-96d9c69c9d55", because: "the schema UId is read from the server result");
		client.Received(1).ExecutePostRequest(BuildUrl, Arg.Is<string>(body =>
			RequestName(body) == "UsrSampleProcess" && RequestPackage(body) == "MyApp"));
	}

	[Test]
	[Description("A failure that still names the created schema came after the save - the tracing switch failed behind a created process (ENG-102111) - so the build's warnings travel with the error: the process exists, and a compile its script task owes must not vanish with the failure.")]
	public void BuildProcess_ShouldRelayTheBuildWarnings_WhenTheFailureCameAfterTheSave() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(BuildUrl, Arg.Any<string>()).Returns(
			"{\"BuildProcessResult\":{\"success\":false,\"schemaName\":\"UsrSampleProcess\","
			+ "\"schemaUId\":\"5c58c4c4-134b-4744-9c67-96d9c69c9d55\","
			+ "\"errorMessage\":\"Process 'UsrSampleProcess' WAS created, but switching process tracing on failed.\","
			+ "\"warnings\":[\"Script task 'Calc' needs a compile.\"]}}");
		CreateBusinessProcessService service = CreateService(client, out _);

		// Act
		Action act = () => service.BuildProcess(Env, new CreateBusinessProcessRequest(SampleDescriptor));

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "the tracing switch the caller asked for failed")
			.Which.Message.Should().Contain("WAS created", because: "the server's own sentence leads the message")
			.And.Contain("Script task 'Calc' needs a compile.",
				because: "the warning describes a process that exists, and dropping it hides the compile it owes");
	}

	[Test]
	[Description("A failure that names no schema leaves nothing behind, so it relays no warnings even if a server sent some: they would describe a build that was rolled back.")]
	public void BuildProcess_ShouldNotRelayWarnings_WhenNothingWasCreated() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(BuildUrl, Arg.Any<string>()).Returns(
			"{\"BuildProcessResult\":{\"success\":false,\"errorMessage\":\"Package 'Custom' was not found.\","
			+ "\"warnings\":[\"Script task 'Calc' needs a compile.\"]}}");
		CreateBusinessProcessService service = CreateService(client, out _);

		// Act
		Action act = () => service.BuildProcess(Env, new CreateBusinessProcessRequest(SampleDescriptor));

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "the build failed")
			.Which.Message.Should().NotContain("needs a compile",
				because: "a rolled-back build owes nothing, so its warnings would describe a state that does not exist");
	}

	[Test]
	[Description("Surfaces the server's errorMessage as an exception when the BuildProcess result reports success=false.")]
	public void BuildProcess_ShouldThrowWithServerMessage_WhenSuccessFalse() {
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(BuildUrl, Arg.Any<string>()).Returns(
			"{\"BuildProcessResult\":{\"success\":false,\"errorMessage\":\"Package 'Custom' was not found.\"}}");
		CreateBusinessProcessService service = CreateService(client, out _);

		Action act = () => service.BuildProcess(Env, new CreateBusinessProcessRequest(SampleDescriptor));

		act.Should().Throw<InvalidOperationException>(because: "a server-reported failure must not be swallowed")
			.WithMessage("*Package 'Custom' was not found*");
	}

	[Test]
	[Description("Throws a clear error when the response envelope has no BuildProcessResult payload.")]
	public void BuildProcess_ShouldThrow_WhenResponseShapeUnexpected() {
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(BuildUrl, Arg.Any<string>()).Returns("{}");
		CreateBusinessProcessService service = CreateService(client, out _);

		Action act = () => service.BuildProcess(Env, new CreateBusinessProcessRequest(SampleDescriptor));

		act.Should().Throw<InvalidOperationException>(because: "a missing result payload is an unexpected server response")
			.WithMessage("*unexpected response shape*");
	}

	[Test]
	[Description("Throws (without calling the server) when the target environment is not registered.")]
	public void BuildProcess_ShouldThrow_WhenEnvironmentNotFound() {
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		ISettingsRepository settings = Substitute.For<ISettingsRepository>();
		settings.FindEnvironment(Env).Returns((EnvironmentSettings)null);
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		var service = new CreateBusinessProcessService(TargetEnvironments.Registered(settings),
			Substitute.For<IApplicationClientFactory>(), urlBuilder, Substitute.For<IProcessPageFactsChecker>(), Substitute.For<ILogger>());

		Action act = () => service.BuildProcess(Env, new CreateBusinessProcessRequest(SampleDescriptor));

		act.Should().Throw<InvalidOperationException>(because: "an unknown environment cannot be targeted");
		client.DidNotReceiveWithAnyArgs().ExecutePostRequest(default, default);
	}

	[Test]
	[Description("Rejects a blank descriptor before any environment lookup or server call.")]
	public void BuildProcess_ShouldThrow_WhenDescriptorBlank() {
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		CreateBusinessProcessService service = CreateService(client, out _);

		Action act = () => service.BuildProcess(Env, new CreateBusinessProcessRequest("  "));

		act.Should().Throw<ArgumentException>(because: "a process descriptor is required");
		client.DidNotReceiveWithAnyArgs().ExecutePostRequest(default, default);
	}

	private static string RequestName(string body) => Wrapped(body)?["name"]?.GetValue<string>();

	private static string RequestPackage(string body) => Wrapped(body)?["packageName"]?.GetValue<string>();

	// The service wraps the descriptor under a "request" property (ProcessDesignService BodyStyle=Wrapped).
	private static JsonNode Wrapped(string body) => JsonNode.Parse(body)?["request"];
	[Test]
	[Description("A response body that is not the BuildProcess envelope is reported as an UNREADABLE response whose outcome is unknown, not as a raw System.Text.Json message. This path had the same unguarded deserialization as modify, where manual testing on ENG-92713 actually hit it; nobody has tripped it here yet, which is exactly why it needs the guard rather than the luck.")]
	public void BuildProcess_ShouldReportAnUnreadableResponse_WhenTheBodyIsNotTheEnvelope() {
		// Arrange — valid JSON, wrong document: what a server-side serialization failure returns
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		// Root is not an object at all — the shape the parser could not map on the real hit (Path: $). An error
		// DOCUMENT that is an object deserializes into an all-null envelope and is already covered by the
		// "unexpected response shape" branch; only a body the parser cannot map reaches this guard.
		client.ExecutePostRequest(BuildUrl, Arg.Any<string>()).Returns(
			"[{\"ExceptionType\":\"System.Runtime.Serialization.SerializationException\"}]");
		CreateBusinessProcessService service = CreateService(client, out _);

		// Act
		Action act = () => service.BuildProcess(Env, new CreateBusinessProcessRequest(SampleDescriptor, "MyApp"));

		// Assert
		InvalidOperationException thrown = act.Should().Throw<InvalidOperationException>(
			because: "an unreadable response is a real outcome and has to be named as one").Which;
		thrown.Message.Should().Contain("UNKNOWN",
			because: "the process may or may not have been created, and the caller has to re-read before "
				+ "retrying rather than assume either way");
		thrown.Message.Should().NotContain("BytePositionInLine",
			because: "a .NET parser message is written for a developer reading a stack trace, and this one "
				+ "reaches an agent that cannot act on it");
		thrown.InnerException.Should().BeOfType<JsonException>(
			because: "the parser failure is kept for whoever does want it, just not as the message");
	}

	[Test]
	[Description("When the server answers WCF's request-deserialization error string instead of the envelope, the build is reported as having created NO process, with the server's text quoted - the request never reached the build, so the outcome is known.")]
	public void BuildProcess_ShouldReportNothingCreated_WhenTheServerCouldNotReadTheRequest() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(BuildUrl, Arg.Any<string>()).Returns(
			"\"The formatter threw an exception while trying to deserialize the message: There was an error while "
			+ "trying to deserialize parameter http://tempuri.org/:request.\"");
		CreateBusinessProcessService service = CreateService(client, out _);

		// Act
		Action act = () => service.BuildProcess(Env, new CreateBusinessProcessRequest(SampleDescriptor, "MyApp"));

		// Assert
		InvalidOperationException thrown = act.Should().Throw<InvalidOperationException>(
			because: "the server answered an error, not a result").Which;
		thrown.Message.Should().Contain("could not read the request, so the process was NOT created",
			because: "a request the server could not read ran no build, so no process exists");
		thrown.Message.Should().Contain("get-tool-contract create-business-process",
			because: "the caller is pointed at the contract of the tool it called");
		thrown.Message.Should().Contain("The server said: The formatter threw an exception",
			because: "the quoted text says what failed");
		thrown.Message.Should().NotContain("UNKNOWN", because: "the outcome of an unread request is known");
	}

	[Test]
	[Description("Any other bare error string keeps the build's outcome UNKNOWN - it may come after the save - and quotes the server's text, cut at 400 characters so a long fault does not flood the message.")]
	public void BuildProcess_ShouldKeepTheOutcomeUnknown_AndQuoteTheServerCapped_WhenAnotherErrorStringComesBack() {
		// Arrange
		string longFault = "Object reference not set. " + new string('x', 500);
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(BuildUrl, Arg.Any<string>()).Returns($"\"{longFault}\"");
		CreateBusinessProcessService service = CreateService(client, out _);

		// Act
		Action act = () => service.BuildProcess(Env, new CreateBusinessProcessRequest(SampleDescriptor, "MyApp"));

		// Assert
		InvalidOperationException thrown = act.Should().Throw<InvalidOperationException>(
			because: "the body is not the result envelope").Which;
		thrown.Message.Should().Contain("UNKNOWN",
			because: "a failure after the save may have created the process, so only a re-read can tell");
		thrown.Message.Should().EndWith($" The server said: {longFault[..400]}...",
			because: "the server's text is quoted and cut at 400 characters");
	}


	[Test]
	[Description("confirmSignalThrow is posted only when the caller confirmed, never as false - a package that predates the gate refuses an undeclared key - and a copy written into the descriptor itself is refused before sending, so the consent travels only through its own argument.")]
	public void BuildProcess_ShouldPostTheSignalThrowConsent_OnlyWhenConfirmed() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		System.Collections.Generic.List<string> posted = [];
		client.ExecutePostRequest(BuildUrl, Arg.Do<string>(posted.Add)).Returns(
			"{\"BuildProcessResult\":{\"success\":true,\"schemaName\":\"UsrSampleProcess\"}}");
		CreateBusinessProcessService service = CreateService(client, out _);
		const string smuggled =
			"{\"name\":\"UsrSampleProcess\",\"packageName\":\"Custom\",\"elements\":[],\"flows\":[],\"confirmSignalThrow\":true}";

		// Act
		service.BuildProcess(Env, new CreateBusinessProcessRequest(SampleDescriptor, ConfirmSignalThrow: true));
		service.BuildProcess(Env, new CreateBusinessProcessRequest(SampleDescriptor));
		Action smuggle = () => service.BuildProcess(Env, new CreateBusinessProcessRequest(smuggled));

		// Assert
		Wrapped(posted[0])!["confirmSignalThrow"]!.GetValue<bool>().Should().BeTrue(
			because: "the user's yes is posted as the request's own member");
		Wrapped(posted[1])!.AsObject().ContainsKey("confirmSignalThrow").Should().BeFalse(
			because: "an unconfirmed build sends no member, which the server reads as false");
		smuggle.Should().Throw<InvalidOperationException>()
			.WithMessage("*'confirmSignalThrow' is not a key of the descriptor - the user's yes goes in the 'confirm-signal-throw' argument*",
				because: "a consent written into the descriptor is refused with a pointer to the argument it belongs in");
		posted.Should().HaveCount(2, because: "the refused descriptor is never posted");
	}

	[Test]
	[Description("A build refused for the user's consent reports the server's sentence with its errorCode, so a caller can tell a question for the user from a fault to fix.")]
	public void BuildProcess_ShouldReportTheErrorCode_WhenTheServerRefusesForConsent() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(BuildUrl, Arg.Any<string>()).Returns(
			"{\"BuildProcessResult\":{\"success\":false,\"errorCode\":\"signal-throw-confirmation-required\","
			+ "\"errorMessage\":\"This write adds a throw of the signal 'UsrX' (0 run(s) waiting for it now and 0 enabled process(es) that start on it), which reaches the whole environment, not only this process. Nothing was saved.\"}}");
		CreateBusinessProcessService service = CreateService(client, out _);

		// Act
		Action act = () => service.BuildProcess(Env, new CreateBusinessProcessRequest(SampleDescriptor));

		// Assert
		act.Should().Throw<InvalidOperationException>()
			.Which.Message.Should().StartWith("This write adds a throw of the signal 'UsrX'",
				because: "the server's own sentence leads the message")
			.And.EndWith("(errorCode: signal-throw-confirmation-required)",
				because: "the code names the refusal as a question for the user");
	}

	[Test]
	[Description("APD-21134: a build the platform refused for DayOfWeek carries the remedy, and the builder's outcome still decides whether nothing was applied.")]
	public void BuildProcess_ShouldAddTheFormulaRemedy_WhenTheEngineDoesNotKnowAName() {
		// Arrange
		string refusal = ProcessFormulaRefusalTests.DayOfWeekRefusal + ". Nothing was left behind.";
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient, IStatusPreservingApplicationClient>();
		((IStatusPreservingApplicationClient)client)
			.SendKeepingStatus(default, default, default, default, default, default, default)
			.ReturnsForAnyArgs(new SiteHttpResponse(200,
				"{\"BuildProcessResult\":{\"success\":false,\"outcome\":\"refused\",\"errorMessage\":"
				+ JsonSerializer.Serialize(refusal) + "}}"));
		CreateBusinessProcessService service = CreateService(client, out _);
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin(soleWriteCall: true);

		// Act
		Action act = () => service.BuildProcess(Env, new CreateBusinessProcessRequest(SampleDescriptor));

		// Assert
		string message = act.Should().Throw<InvalidOperationException>().Which.Message;
		message.Should().StartWith(refusal);
		message.Should().Contain(ProcessFormulaRefusal.DayOfWeekRemedy);
		capture.LastProvesNothingApplied.Should().BeTrue(
			because: "the remedy is clio's text and does not touch the outcome the builder sent");
	}

}
