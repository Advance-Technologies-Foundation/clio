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
/// HTTP-layer tests for <see cref="ModifyBusinessProcessService"/>: the wrapped <c>{"request":{name|uid, operations}}</c>
/// body, the resolved ModifyProcess route, and each response branch. The command tests substitute the service, so
/// this is the only coverage of the actual clio→server contract for modify.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class ModifyBusinessProcessServiceTests {

	private const string Env = "sandbox";
	private const string ModifyUrl = "http://sandbox/0/rest/ProcessDesignService/ModifyProcess";
	private const string Operations = "[{\"op\":\"addParameter\",\"parameter\":{\"name\":\"Amount\",\"type\":\"Integer\"}}]";

	private static ModifyBusinessProcessService CreateService(IApplicationClient client) {
		EnvironmentSettings env = new() { Uri = "http://sandbox", Login = "Supervisor", Password = "Supervisor" };
		ISettingsRepository settings = Substitute.For<ISettingsRepository>();
		settings.FindEnvironment(Env).Returns(env);
		IApplicationClientFactory factory = Substitute.For<IApplicationClientFactory>();
		factory.CreateEnvironmentClient(env).Returns(client);
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(ServiceUrlBuilder.KnownRoute.ModifyProcess, env).Returns(ModifyUrl);
		return new ModifyBusinessProcessService(TargetEnvironments.Registered(settings), factory, urlBuilder, Substitute.For<IProcessPageFactsChecker>(), Substitute.For<ILogger>());
	}

	[Test]
	[Description("ENG-103085: a filter nested inside setElement's readData STOPS the edit before anything is posted, and the refusal points to the setFilter operation.")]
	public void ModifyProcess_ShouldNotPost_WhenABlockCarriesAKeyTheServerWouldDrop() {
		// Arrange
		IApplicationClient client = Substitute.For<IApplicationClient>();
		ModifyBusinessProcessService service = CreateService(client);
		const string operations = "[{\"op\":\"setElement\",\"elementName\":\"Read1\",\"elementUpdate\":"
			+ "{\"readData\":{\"source\":\"Contact\",\"filter\":{}}}}]";

		// Act
		Action act = () => service.ModifyProcess(Env, new ModifyBusinessProcessRequest("UsrProc", null, operations));

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("*'elementUpdate.readData.filter'*setFilter*",
			because: "the refusal names the misplaced key and the operation that sets a filter");
		client.DidNotReceive().ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>());
	}

	[Test]
	[Description("Posts the process identity + operations array wrapped under 'request' to the ModifyProcess route and returns the applied-operation count on success.")]
	public void ModifyProcess_ShouldPostWrappedRequestToModifyRoute_AndReturnResult_OnSuccess() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(ModifyUrl, Arg.Any<string>()).Returns(
			"{\"ModifyProcessResult\":{\"success\":true,\"schemaName\":\"UsrProc\",\"schemaUId\":\"5c58c4c4-134b-4744-9c67-96d9c69c9d55\",\"appliedOperations\":1}}");
		ModifyBusinessProcessService service = CreateService(client);

		// Act
		ModifyBusinessProcessResult result = service.ModifyProcess(Env,
			new ModifyBusinessProcessRequest("UsrProc", null, Operations));

		// Assert
		result.AppliedOperations.Should().Be(1, because: "the applied-operation count is read from the server result");
		result.SchemaName.Should().Be("UsrProc", because: "the edited schema name is returned");
		client.Received(1).ExecutePostRequest(ModifyUrl, Arg.Is<string>(body =>
			Wrapped(body)["name"].GetValue<string>() == "UsrProc" && Wrapped(body)["operations"] is JsonArray));
	}

	[Test]
	[Description("Posts an empty timerWait block on addElement and on setElement as an empty object, never dropped or turned into null: on setElement a null block means 'no change' and on addElement a missing one is refused, while the server decides what an empty one means (a timer with no wait of its own).")]
	public void ModifyProcess_ShouldPassAnEmptyTimerWaitBlockThrough_AsAnEmptyObject() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		string posted = null;
		client.ExecutePostRequest(ModifyUrl, Arg.Do<string>(body => posted = body)).Returns(
			"{\"ModifyProcessResult\":{\"success\":true,\"schemaName\":\"UsrProc\",\"appliedOperations\":2}}");
		ModifyBusinessProcessService service = CreateService(client);
		const string operations = "[{\"op\":\"addElement\",\"element\":{\"name\":\"Wait1\",\"type\":\"timerWait\","
			+ "\"timerWait\":{}}},{\"op\":\"setElement\",\"elementName\":\"Wait2\",\"elementUpdate\":{\"timerWait\":{}}}]";

		// Act
		service.ModifyProcess(Env, new ModifyBusinessProcessRequest("UsrProc", null, operations));

		// Assert
		posted.Should().NotBeNull(because: "an empty timerWait block is not refused before sending");
		JsonArray sent = Wrapped(posted)["operations"]!.AsArray();
		JsonNode added = sent[0]!["element"]!["timerWait"];
		JsonNode updated = sent[1]!["elementUpdate"]!["timerWait"];
		added.Should().BeOfType<JsonObject>(because: "addElement's block arrives as an object; what was posted: {0}", posted);
		added!.AsObject().Count.Should().Be(0, because: "addElement's block arrives empty, with nothing added to it");
		updated.Should().BeOfType<JsonObject>(because: "setElement's block arrives as an object, not as the null that "
			+ "means no change; what was posted: {0}", posted);
		updated!.AsObject().Count.Should().Be(0, because: "setElement's block arrives empty, with nothing added to it");
	}

	[Test]
	[Description("confirmLayoutChange is posted on EVERY edit, false included. The server reads an absent "
		+ "member as a caller built before the layout gate existed - one that cannot answer a refusal - and "
		+ "applies the edit rather than blocking it. Sending the member only when true would therefore put "
		+ "this client in that class on exactly the requests where the user has NOT agreed, and the gate "
		+ "would never fire for clio at all.")]
	public void ModifyProcess_ShouldPostTheConfirmationMember_EvenWhenItIsFalse() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(ModifyUrl, Arg.Any<string>()).Returns(
			"{\"ModifyProcessResult\":{\"success\":true,\"schemaName\":\"UsrProc\",\"appliedOperations\":1}}");
		ModifyBusinessProcessService service = CreateService(client);

		// Act
		service.ModifyProcess(Env, new ModifyBusinessProcessRequest("UsrProc", null, Operations));

		// Assert
		client.Received(1).ExecutePostRequest(ModifyUrl, Arg.Is<string>(body =>
			Wrapped(body)["confirmLayoutChange"] != null
			&& Wrapped(body)["confirmLayoutChange"].GetValue<bool>() == false));
	}

	[Test]
	[Description("Reads the server's warnings[] off a SUCCESSFUL edit — the channel that carries the two outcomes which apply but are not what a caller assumes, and which an undeclared member would drop in silence.")]
	public void ModifyProcess_ShouldReadWarnings_WhenServerReportsThemOnASuccessfulEdit() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(ModifyUrl, Arg.Any<string>()).Returns(
			"{\"ModifyProcessResult\":{\"success\":true,\"schemaName\":\"UsrProc\",\"appliedOperations\":1,"
			+ "\"warnings\":[\"Connection 'OmniChat' is not registered\"]}}");
		ModifyBusinessProcessService service = CreateService(client);

		// Act
		ModifyBusinessProcessResult result = service.ModifyProcess(Env,
			new ModifyBusinessProcessRequest("UsrProc", null, Operations));

		// Assert
		result.Warnings.Should().ContainSingle(because: "a warning the server reported must reach the caller, and an "
			+ "undeclared member deserializes to null with nothing red anywhere");
		result.Warnings[0].Should().Contain("OmniChat",
			because: "the warning names WHICH connection is affected, which is the only actionable part of it");
	}

	[Test]
	[Description("Leaves Warnings null when the server reports none, so the absent case cannot be mistaken for an empty-but-present list by a caller that enumerates it.")]
	public void ModifyProcess_ShouldLeaveWarningsNull_WhenServerReportsNone() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(ModifyUrl, Arg.Any<string>()).Returns(
			"{\"ModifyProcessResult\":{\"success\":true,\"schemaName\":\"UsrProc\",\"appliedOperations\":1}}");
		ModifyBusinessProcessService service = CreateService(client);

		// Act
		ModifyBusinessProcessResult result = service.ModifyProcess(Env,
			new ModifyBusinessProcessRequest("UsrProc", null, Operations));

		// Assert
		result.Warnings.Should().BeNull(
			because: "the server omits the member when there is nothing to say, and the command handles that with ?? []");
	}

	[Test]
	[Description("Surfaces the server's errorMessage when the ModifyProcess result reports success=false (an aborted edit).")]
	public void ModifyProcess_ShouldThrowWithServerMessage_WhenSuccessFalse() {
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(ModifyUrl, Arg.Any<string>()).Returns(
			"{\"ModifyProcessResult\":{\"success\":false,\"errorMessage\":\"Element 'X' was not found.\"}}");
		ModifyBusinessProcessService service = CreateService(client);

		Action act = () => service.ModifyProcess(Env, new ModifyBusinessProcessRequest("UsrProc", null, Operations));

		act.Should().Throw<InvalidOperationException>(because: "an aborted edit must surface the server message")
			.WithMessage("*Element 'X' was not found*");
	}

	[Test]
	[Description("A failed edit that names the refusing operation carries that index to the caller. The server split appliedOperations into a count plus a nullable failedOperationIndex precisely so a caller need not bisect the batch against a live environment - and clio's success record is built only on success, so this throw is the only path the index can travel. Without this, the split would end at clio's boundary.")]
	public void ModifyProcess_ShouldNameTheRefusingOperation_WhenTheServerReportsAnIndex() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(ModifyUrl, Arg.Any<string>()).Returns(
			"{\"ModifyProcessResult\":{\"success\":false,\"errorMessage\":\"Element 'X' was not found.\","
			+ "\"appliedOperations\":2,\"failedOperationIndex\":2}}");
		ModifyBusinessProcessService service = CreateService(client);

		// Act
		Action act = () => service.ModifyProcess(Env, new ModifyBusinessProcessRequest("UsrProc", null, Operations));

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "an aborted edit still fails the call")
			.WithMessage("*index 2*",
				because: "the caller has to learn WHICH operation refused, which is the whole reason the server "
					+ "reports an index separately from the completion count");
	}

	[Test]
	[Description("A failure that still names the schema came AFTER the save - the tracing switch failed behind a saved edit (ENG-102111). The edit exists, so the layout report is relayed as the elements it touched, never as the re-send offer, which would invite repeating a batch that is already saved; and the edit's warnings travel with the error.")]
	public void ModifyProcess_ShouldReportTheSavedEditsLayoutAndWarnings_WhenTheFailureCameAfterTheSave() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(ModifyUrl, Arg.Any<string>()).Returns(
			"{\"ModifyProcessResult\":{\"success\":false,\"schemaName\":\"UsrProc\","
			+ "\"schemaUId\":\"5c58c4c4-134b-4744-9c67-96d9c69c9d55\",\"appliedOperations\":1,\"failedOperationIndex\":1,"
			+ "\"errorMessage\":\"The edit WAS saved, but switching process tracing failed.\","
			+ "\"warnings\":[\"Script task 'Calc' needs a compile.\"],"
			+ "\"layoutChange\":{\"reason\":\"redraw\",\"elements\":[\"Calc\"]}}}");
		ModifyBusinessProcessService service = CreateService(client);

		// Act
		Action act = () => service.ModifyProcess(Env, new ModifyBusinessProcessRequest("UsrProc", null, Operations));

		// Assert
		string message = act.Should().Throw<InvalidOperationException>(because: "the tracing switch failed")
			.Which.Message;
		message.Should().Contain("Affected elements: Calc.",
			because: "the saved edit's layout report still names what moved");
		message.Should().NotContain("ASK THE USER",
			because: "the edit is saved, so offering to re-send the same operations would apply them twice");
		message.Should().Contain("Script task 'Calc' needs a compile.",
			because: "the warnings describe an edit that exists");
	}

	[Test]
	[Description("A layout refusal comes BEFORE the save, so it names no schema: it is still relayed as the question it is - the elements plus the re-send offer - and the warnings of an edit that was never saved are not. Pins the other side of the schemaUId condition, which a flipped test would turn into a silently dropped question (ENG-102111).")]
	public void ModifyProcess_ShouldRelayTheLayoutQuestion_AndNoWarnings_WhenNothingWasSaved() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(ModifyUrl, Arg.Any<string>()).Returns(
			"{\"ModifyProcessResult\":{\"success\":false,\"appliedOperations\":1,"
			+ "\"errorMessage\":\"This edit re-draws the diagram.\","
			+ "\"warnings\":[\"Script task 'Calc' needs a compile.\"],"
			+ "\"layoutChange\":{\"reason\":\"redraw\",\"elements\":[\"Calc\"]}}}");
		ModifyBusinessProcessService service = CreateService(client);

		// Act
		Action act = () => service.ModifyProcess(Env, new ModifyBusinessProcessRequest("UsrProc", null, Operations));

		// Assert
		string message = act.Should().Throw<InvalidOperationException>(because: "the edit was refused")
			.Which.Message;
		message.Should().Contain("ASK THE USER",
			because: "nothing was saved, so the refusal is a question the caller has to relay");
		message.Should().NotContain("needs a compile",
			because: "warnings of an edit that was never saved would describe a state that does not exist");
	}

	[Test]
	[Description("A failed edit whose failure blames no single operation says nothing about an index. The server sends no index when the failure came after the operation loop, and an older CrtProcessBuilder never sends the field - both mean 'no operation is to blame', so inventing 'index 0' from a missing value would recreate the exact ambiguity the split removed.")]
	public void ModifyProcess_ShouldNotInventAnIndex_WhenTheServerReportsNone() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(ModifyUrl, Arg.Any<string>()).Returns(
			"{\"ModifyProcessResult\":{\"success\":false,\"errorMessage\":\"The schema is invalid.\","
			+ "\"appliedOperations\":2}}");
		ModifyBusinessProcessService service = CreateService(client);

		// Act
		Action act = () => service.ModifyProcess(Env, new ModifyBusinessProcessRequest("UsrProc", null, Operations));

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "an aborted edit still fails the call")
			.Which.Message.Should().NotContain("index",
				because: "an absent index must stay absent - a plain int default would have said 'index 0', "
					+ "which is the ambiguity the nullable field exists to prevent");
	}

	[Test]
	[Description("Throws a clear error when the response envelope has no ModifyProcessResult payload.")]
	public void ModifyProcess_ShouldThrow_WhenResponseShapeUnexpected() {
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(ModifyUrl, Arg.Any<string>()).Returns("{}");
		ModifyBusinessProcessService service = CreateService(client);

		Action act = () => service.ModifyProcess(Env, new ModifyBusinessProcessRequest("UsrProc", null, Operations));

		act.Should().Throw<InvalidOperationException>(because: "a missing result payload is an unexpected server response")
			.WithMessage("*unexpected response shape*");
	}

	[Test]
	[Description("A setElement that names its element in 'element' - the addElement OBJECT on the server - is stopped before anything is posted, and the refusal points to 'elementName'. Sent, it made the server fail the whole request and the caller saw only 'could not read the response'.")]
	public void ModifyProcess_ShouldNotPost_WhenSetElementNamesTheElementInElement() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		ModifyBusinessProcessService service = CreateService(client);
		const string operations = "[{\"op\":\"setElement\",\"element\":\"SendInvoiceEmail\",\"elementUpdate\":"
			+ "{\"email\":{\"attachments\":[{\"sourceElement\":\"Report1\",\"sourceElementParameter\":\"ReportFiles\"}]}}}]";

		// Act
		Action act = () => service.ModifyProcess(Env, new ModifyBusinessProcessRequest("UsrProc", null, operations));

		// Assert
		act.Should().Throw<InvalidOperationException>(
				because: "a name in 'element' cannot be read by the server, so the request must not be sent")
			.WithMessage("Nothing was sent:*operations[0] (setElement)*'element'*\"elementName\": \"SendInvoiceEmail\"*",
				because: "the refusal names the operation and shows the key to use with the caller's own name");
		client.DidNotReceive().ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>());
	}

	[Test]
	[Description("When the server answers WCF's request-deserialization error string instead of the envelope, the edit is reported as NOT applied and the server's text is quoted - the request never reached an operation, so the outcome is known.")]
	public void ModifyProcess_ShouldReportNothingApplied_WhenTheServerCouldNotReadTheRequest() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(ModifyUrl, Arg.Any<string>()).Returns(
			"\"The formatter threw an exception while trying to deserialize the message: There was an error while "
			+ "trying to deserialize parameter http://tempuri.org/:request.\"");
		ModifyBusinessProcessService service = CreateService(client);

		// Act
		Action act = () => service.ModifyProcess(Env, new ModifyBusinessProcessRequest("UsrProc", null, Operations));

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "the server answered an error, not a result")
			.WithMessage("*could not read the request, so the edit was NOT applied*get-tool-contract*"
				+ "The server said: The formatter threw an exception*",
				because: "a request the server could not read ran no operation, and the quoted text says what failed");
	}

	[Test]
	[Description("Any other bare error string keeps the outcome UNKNOWN - it may come after the save - but now quotes the server's text instead of dropping it.")]
	public void ModifyProcess_ShouldKeepTheOutcomeUnknown_AndQuoteTheServer_WhenAnotherErrorStringComesBack() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(ModifyUrl, Arg.Any<string>()).Returns("\"Object reference not set to an instance.\"");
		ModifyBusinessProcessService service = CreateService(client);

		// Act
		Action act = () => service.ModifyProcess(Env, new ModifyBusinessProcessRequest("UsrProc", null, Operations));

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "the body is not the result envelope")
			.WithMessage("*UNKNOWN*The server said: Object reference not set to an instance.",
				because: "a failure after the save may have written the edit, so only a re-read can tell");
	}

	[Test]
	[Description("A request-deserialization fault longer than 400 characters is still reported as NOT applied, and the quoted server text is cut at 400 characters with an ellipsis so a long fault does not flood the message.")]
	public void ModifyProcess_ShouldCapTheQuotedServerText_At400Characters() {
		// Arrange
		string longFault = "The formatter threw an exception while trying to deserialize the message: "
			+ new string('x', 500);
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(ModifyUrl, Arg.Any<string>()).Returns($"\"{longFault}\"");
		ModifyBusinessProcessService service = CreateService(client);

		// Act
		Action act = () => service.ModifyProcess(Env, new ModifyBusinessProcessRequest("UsrProc", null, Operations));

		// Assert
		InvalidOperationException thrown = act.Should().Throw<InvalidOperationException>(
			because: "the server answered an error, not a result").Which;
		thrown.Message.Should().Contain("the edit was NOT applied",
			because: "the cut does not change what the fault says about the outcome");
		thrown.Message.Should().EndWith($" The server said: {longFault[..400]}...",
			because: "the server's text is quoted and cut at 400 characters");
	}

	[Test]
	[Description("Rejects a request with neither a process name nor a uid before any server call.")]
	public void ModifyProcess_ShouldThrow_WhenNeitherNameNorUid() {
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		ModifyBusinessProcessService service = CreateService(client);

		Action act = () => service.ModifyProcess(Env, new ModifyBusinessProcessRequest(null, null, Operations));

		act.Should().Throw<ArgumentException>(because: "a modify target (name or uid) is required");
		client.DidNotReceiveWithAnyArgs().ExecutePostRequest(default, default);
	}

	[Test]
	[Description("Rejects operations content that is not a JSON array.")]
	public void ModifyProcess_ShouldThrow_WhenOperationsNotArray() {
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		ModifyBusinessProcessService service = CreateService(client);

		Action act = () => service.ModifyProcess(Env, new ModifyBusinessProcessRequest("UsrProc", null, "{}"));

		act.Should().Throw<InvalidOperationException>(because: "operations must be a JSON array of operations")
			.WithMessage("*array*");
	}

	// The service wraps the request under a "request" property (ProcessDesignService BodyStyle=Wrapped).
	private static JsonNode Wrapped(string body) => JsonNode.Parse(body)["request"];
	[Test]
	[Description("A response body that is not the ModifyProcess envelope is reported as an UNREADABLE response whose outcome is unknown, not as a raw System.Text.Json message. A server-side serialization failure returns exactly such a body, and it arrives on the one path where the caller most needs to know whether the edit landed — feeding a described approval block back verbatim reached it on ENG-92713.")]
	public void ModifyProcess_ShouldReportAnUnreadableResponse_WhenTheBodyIsNotTheEnvelope() {
		// Arrange — the shape a server-side deserialization failure returns: valid JSON, wrong document
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		// Root is not an object at all, which is what the parser reported on the real hit (Path: $). An error
		// DOCUMENT that happens to be an object deserializes into an all-null envelope instead and is already
		// covered by the "unexpected response shape" branch; only a body the parser cannot map reaches this guard.
		client.ExecutePostRequest(ModifyUrl, Arg.Any<string>()).Returns(
			"[{\"ExceptionType\":\"System.Runtime.Serialization.SerializationException\"}]");
		ModifyBusinessProcessService service = CreateService(client);

		// Act
		Action act = () => service.ModifyProcess(Env, new ModifyBusinessProcessRequest("UsrProc", null, Operations));

		// Assert
		InvalidOperationException thrown = act.Should().Throw<InvalidOperationException>(
			because: "an unreadable response is a real outcome and has to be named as one").Which;
		thrown.Message.Should().Contain("UNKNOWN",
			because: "the write may or may not have landed, and saying so is the only honest report — the caller "
				+ "has to re-read before retrying rather than assume either way");
		thrown.Message.Should().NotContain("BytePositionInLine",
			because: "a .NET parser message names a type and a byte offset, which is written for a developer "
				+ "reading a stack trace and is unusable to the agent that receives it");
		thrown.InnerException.Should().BeOfType<JsonException>(
			because: "the parser failure is kept for a developer who does want it, just not as the message");
	}


	[Test]
	[Description("confirmSignalThrow and confirmRunningInstances are posted only when the caller confirmed each, and never as false: a package that predates the gates refuses an undeclared key, and an absent member is false to the server.")]
	public void ModifyProcess_ShouldPostEachConsent_OnlyWhenConfirmed() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		System.Collections.Generic.List<string> posted = [];
		client.ExecutePostRequest(ModifyUrl, Arg.Do<string>(posted.Add)).Returns(
			"{\"ModifyProcessResult\":{\"success\":true,\"schemaName\":\"UsrProc\",\"appliedOperations\":1}}");
		ModifyBusinessProcessService service = CreateService(client);

		// Act
		service.ModifyProcess(Env, new ModifyBusinessProcessRequest("UsrProc", null, Operations));
		service.ModifyProcess(Env, new ModifyBusinessProcessRequest("UsrProc", null, Operations,
			ConfirmSignalThrow: true));
		service.ModifyProcess(Env, new ModifyBusinessProcessRequest("UsrProc", null, Operations,
			ConfirmRunningInstances: true));

		// Assert
		JsonObject plain = Wrapped(posted[0])!.AsObject();
		plain.ContainsKey("confirmSignalThrow").Should().BeFalse(because: "an unconfirmed edit sends no signal consent");
		plain.ContainsKey("confirmRunningInstances").Should().BeFalse(
			because: "an unconfirmed edit sends no running-instances consent");
		Wrapped(posted[1])!["confirmSignalThrow"]!.GetValue<bool>().Should().BeTrue(
			because: "the user's yes to the throw is posted");
		Wrapped(posted[1])!.AsObject().ContainsKey("confirmRunningInstances").Should().BeFalse(
			because: "one consent does not carry the other");
		Wrapped(posted[2])!["confirmRunningInstances"]!.GetValue<bool>().Should().BeTrue(
			because: "the user's yes to stranding the runs is posted");
		Wrapped(posted[2])!.AsObject().ContainsKey("confirmSignalThrow").Should().BeFalse(
			because: "one consent does not carry the other");
	}

	[Test]
	[Description("An edit refused for the user's consent reports the server's sentence with its errorCode, so a caller can tell a question for the user from a fault to fix.")]
	public void ModifyProcess_ShouldReportTheErrorCode_WhenTheServerRefusesForConsent() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(ModifyUrl, Arg.Any<string>()).Returns(
			"{\"ModifyProcessResult\":{\"success\":false,\"errorCode\":\"running-instances-confirmation-required\","
			+ "\"errorMessage\":\"This write removes the wait 'W' (1 run(s) stopped at it) while 2 run(s) of this process version are still running. Nothing was saved. Tell the user how many runs would be stranded (or that they could not be counted), and that a stranded run stays Running until someone cancels it. Send the same request again with confirm-running-instances=true only after the user said yes; or take the edit as a new version, which leaves the running instances on this one.\"}}");
		ModifyBusinessProcessService service = CreateService(client);

		// Act
		Action act = () => service.ModifyProcess(Env, new ModifyBusinessProcessRequest("UsrProc", null, Operations));

		// Assert
		act.Should().Throw<InvalidOperationException>()
			.Which.Message.Should().StartWith("This write removes the wait 'W'",
				because: "the server's own sentence leads the message")
			.And.Contain("(errorCode: running-instances-confirmation-required)",
				because: "the code names the refusal as a question for the user");
	}

	[TestCase("running-instances-confirmation-required", null, true, true,
		TestName = "ModifyProcess_ShouldProveNothingApplied_WhenTheServerAsksAboutRunningInstancesBeforeTheSave")]
	[TestCase("signal-throw-confirmation-required", null, true, true,
		TestName = "ModifyProcess_ShouldProveNothingApplied_WhenTheServerAsksForTheThrowBeforeTheSave")]
	[TestCase("running-instances-confirmation-required", null, false, false,
		TestName = "ModifyProcess_ShouldNotProve_WhenTheCaptureIsNotDeclared")]
	[TestCase("running-instances-confirmation-required", "5c58c4c4-134b-4744-9c67-96d9c69c9d55", true, false,
		TestName = "ModifyProcess_ShouldNotProve_WhenTheRefusalNamesASavedSchema")]
	[Description("An edit refused for the user's yes, asked before the save, records the site's answer as applying nothing")]
	public void ModifyProcess_ShouldProveNothingApplied_OnlyForAQuestionAskedBeforeTheSave(string errorCode,
		string schemaUId, bool declared, bool proves) {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient, IStatusPreservingApplicationClient>();
		((IStatusPreservingApplicationClient)client)
			.SendKeepingStatus(default, default, default, default, default, default, default)
			.ReturnsForAnyArgs(new SiteHttpResponse(200, "{\"ModifyProcessResult\":{\"success\":false"
				+ $",\"errorCode\":\"{errorCode}\""
				+ (schemaUId is null ? "" : $",\"schemaUId\":\"{schemaUId}\"")
				+ ",\"errorMessage\":\"This edit removes the wait 'W'. Nothing was saved.\"}}"));
		ModifyBusinessProcessService service = CreateService(client);
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin(soleWriteCall: declared);

		// Act
		Action act = () => service.ModifyProcess(Env, new ModifyBusinessProcessRequest("UsrProc", null, Operations));

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("This edit removes the wait 'W'*",
			because: "the server's sentence is the failure either way");
		capture.LastProvesNothingApplied.Should().Be(proves,
			because: "only a pre-save question answered to the one write proves the edit wrote nothing");
		(capture.Last is not null).Should().Be(schemaUId is null,
			because: "a pre-save refusal is recorded even when it proves nothing, and one naming a saved schema is not");
		if (proves) {
			capture.LastDiagnostic.RetryAdvice.Should().Be(DataWriteDiagnostic.ConfirmationRequiredAdvice,
				because: "the next step is the user's answer, not a fix of the request");
		}
	}

	[Test]
	[Description("An edit refused without a pre-save code records no site answer, so the result says nothing it cannot prove")]
	public void ModifyProcess_ShouldRecordNothing_WhenTheRefusalIsNotAPreSaveQuestion() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient, IStatusPreservingApplicationClient>();
		((IStatusPreservingApplicationClient)client)
			.SendKeepingStatus(default, default, default, default, default, default, default)
			.ReturnsForAnyArgs(new SiteHttpResponse(200,
				"{\"ModifyProcessResult\":{\"success\":false,\"errorMessage\":\"Element 'X' not found.\"}}"));
		ModifyBusinessProcessService service = CreateService(client);
		using SiteResponseCapture.Scope capture = SiteResponseCapture.Begin(soleWriteCall: true);

		// Act
		Action act = () => service.ModifyProcess(Env, new ModifyBusinessProcessRequest("UsrProc", null, Operations));

		// Assert
		act.Should().Throw<InvalidOperationException>().WithMessage("Element 'X' not found.*",
			because: "the server's sentence is the failure");
		capture.Last.Should().BeNull(because: "only a refusal asked before the save is recorded on this path");
	}

	[Test]
	[Description("APD-21134: an edit the platform refused for a name its formula engine does not know (TimeZoneInfo in a rehearsal) carries the remedy after the platform's own sentence.")]
	public void ModifyProcess_ShouldAddTheFormulaRemedy_WhenTheEngineDoesNotKnowAName() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(ModifyUrl, Arg.Any<string>()).Returns(
			"{\"ModifyProcessResult\":{\"success\":false,\"errorMessage\":"
			+ JsonSerializer.Serialize(ProcessFormulaRefusalTests.TimeZoneRefusal) + ",\"failedOperationIndex\":1}}");
		ModifyBusinessProcessService service = CreateService(client);

		// Act
		Action act = () => service.ModifyProcess(Env, new ModifyBusinessProcessRequest("UsrProc", null, Operations));

		// Assert
		string message = act.Should().Throw<InvalidOperationException>().Which.Message;
		message.Should().StartWith(ProcessFormulaRefusalTests.TimeZoneRefusal,
			because: "the platform's verdict leads");
		message.Should().Contain("script task",
			because: "no formula can convert time zones, so the caller is told where the conversion can live");
		message.Should().EndWith(ProcessFormulaRefusal.UsableNamesSentence,
			because: "the remedy comes last");
		message.IndexOf("The operation at index 1 is the one that refused.", StringComparison.Ordinal).Should()
			.BeInRange(ProcessFormulaRefusalTests.TimeZoneRefusal.Length,
				message.IndexOf("script task", StringComparison.Ordinal),
				because: "the operation index stays next to the platform's verdict, before the longer remedy");
	}
}
