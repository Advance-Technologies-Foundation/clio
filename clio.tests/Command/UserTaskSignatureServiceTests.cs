using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Clio.Command;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>
/// HTTP-layer tests of <see cref="UserTaskSignatureService"/>: the route, the wrapped request, the projection of the
/// answer and each way it can fail. The command tests substitute the service.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class UserTaskSignatureServiceTests {

	private const string Url = "http://sandbox/0/rest/ProcessDesignService/GetUserTaskSignature";

	private IApplicationClient _client;
	private UserTaskSignatureService _sut;

	[SetUp]
	public void SetUp() {
		_client = Substitute.For<IApplicationClient>();
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(ServiceUrlBuilder.KnownRoute.GetUserTaskSignature).Returns(Url);
		_sut = new UserTaskSignatureService(_client, urlBuilder);
	}

	private void Answer(string response) =>
		_client.ExecutePostRequest(Url, Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(response);

	private void AnswerSignature(string members) =>
		Answer("{\"GetUserTaskSignatureResult\":{\"success\":true," + members + "}}");

	[Test]
	[Description("The request names the task in the wrapped body the service takes, the read is bounded in time, and every member of the answer arrives, list items included.")]
	public void Read_ShouldSendTheNameAndProjectEveryMember_WhenTheTaskIsFound() {
		// Arrange
		string body = null;
		_client.ExecutePostRequest(Url, Arg.Do<string>(text => body = text), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns("""
				{"GetUserTaskSignatureResult":{"success":true,"name":"UsrInvoice","uid":"u-1","caption":"Create invoice",
				"description":"Creates it","packageName":"UsrBilling","onPalette":true,"deprecated":true,"classLoaded":false,
				"parameters":[
				{"name":"Account","caption":"Customer","description":"Who pays","type":"Lookup","direction":"In",
				"isRequired":true,"isResult":false,"referenceSchema":"Account"},
				{"name":"Lines","type":"CompositeObjectList","direction":"Variable","isRequired":false,"isResult":true,
				"itemProperties":[{"name":"Price","type":"Money","direction":"In","isRequired":false,"isResult":false}]}]}}
				""");

		// Act
		UserTaskSignature signature = _sut.Read("Usr\"Invoice");

		// Assert
		using JsonDocument sent = JsonDocument.Parse(body);
		sent.RootElement.GetProperty("request").GetProperty("userTaskName").GetString().Should().Be("Usr\"Invoice",
			because: "the name travels as data inside the wrapped request");
		// The timeout is what stops a stalled environment from outlasting the time an MCP client waits.
		_client.Received(1).ExecutePostRequest(Url, Arg.Any<string>(),
			UserTaskSignatureService.RequestTimeoutMilliseconds, Arg.Any<int>(), Arg.Any<int>());
		signature.Should().BeEquivalentTo(new UserTaskSignature {
			Name = "UsrInvoice", UId = "u-1", Caption = "Create invoice", Description = "Creates it",
			PackageName = "UsrBilling", OnPalette = true, Deprecated = true, ClassLoaded = false,
			Guidance = "process-parameters",
			Parameters = [
				new UserTaskSignatureParameter {
					Name = "Account", Caption = "Customer", Description = "Who pays", Type = "Lookup", Direction = "In",
					IsRequired = true, ReferenceSchema = "Account"
				},
				new UserTaskSignatureParameter {
					Name = "Lines", Type = "CompositeObjectList", Direction = "Variable", IsResult = true,
					ItemProperties = [new UserTaskSignatureParameter { Name = "Price", Type = "Money", Direction = "In" }]
				}
			]
		}, because: "a member that is dropped on the way is a parameter fact the agent has to guess");
	}

	[Test]
	[Description("An unknown load state stays unknown and a task without parameters gives an empty list.")]
	public void Read_ShouldKeepTheUnknown_WhenTheAnswerLeavesMembersOut() {
		// Arrange
		AnswerSignature("\"name\":\"UsrTask\",\"uid\":\"u\",\"onPalette\":false,\"deprecated\":false");

		// Act
		UserTaskSignature signature = _sut.Read("UsrTask");

		// Assert
		signature.ClassLoaded.Should().BeNull(because: "the package leaves it out when it cannot tell, and false would order a compile");
		signature.Parameters.Should().BeEmpty(because: "a task without parameters has an empty list, not an absent one");
	}

	[TestCase("\"useInstead\":\"readData\"", "process-read-data")]
	[TestCase("\"useInstead\":\"changeData\"", "process-data-elements")]
	[TestCase("\"useInstead\":\"addData\"", "process-add-data")]
	[TestCase("\"useInstead\":\"deleteData\"", "process-delete-data")]
	[TestCase("\"useInstead\":\"changeAccessRights\"", "process-access-rights")]
	[TestCase("\"useInstead\":\"performTask\"", "process-perform-task")]
	[TestCase("\"useInstead\":\"sendEmail\"", "process-send-email")]
	[TestCase("\"useInstead\":\"sendChatMessage\"", "process-send-chat-message")]
	[TestCase("\"useInstead\":\"callCreatioAi\"", "process-call-creatio-ai")]
	[TestCase("\"useInstead\":\"openEditPage\"", "process-open-edit-page")]
	[TestCase("\"useInstead\":\"preconfiguredPage\"", "process-preconfigured-page")]
	[TestCase("\"useInstead\":\"approval\"", "process-approval")]
	[TestCase("\"useInstead\":\"fileProcessing\"", "process-files")]
	[TestCase("\"useInstead\":\"webService\"", "process-web-service")]
	[TestCase("\"useInstead\":\"someNewerElement\"", null)]
	[TestCase("\"cannotBuildReason\":\"This task cannot be built here.\"", null)]
	[TestCase("\"useInstead\":null", "process-parameters")]
	[Description("The guide is the one of the element to use instead; a task placed as a userTask gets the guide about mapping, and one that cannot be built or that clio does not know gets none.")]
	public void Read_ShouldNameTheGuide_WhenOneAnswersTheNextQuestion(string member, string expected) {
		// Arrange
		AnswerSignature("\"name\":\"Task\",\"uid\":\"u\"," + member);

		// Act
		string guidance = _sut.Read("Task").Guidance;

		// Assert
		guidance.Should().Be(expected, because: "a wrong guide sends the agent to build the wrong element");
	}

	[Test]
	[Description("Every guide the signature can name is published by the knowledge library, so a get-guidance call for it answers.")]
	public void Guides_ShouldBePublished_WhenTheyAreNamed() {
		// Arrange
		using JsonDocument fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory,
			"Command", "McpServer", "Fixtures", "curated-knowledge-names.json")));
		string[] published = [.. fixture.RootElement.GetProperty("availableNames").EnumerateArray()
			.Select(name => name.GetString())];

		// Act
		IEnumerable<string> named = UserTaskGuides.ByElementType.Values.Append(UserTaskGuides.GenericTaskGuide);

		// Assert
		named.Should().BeSubsetOf(published, because: "a guide nobody published answers with an error");
	}

	[Test]
	[Description("A refusal of the package is given to the caller in the words of the package.")]
	public void Read_ShouldThrowTheReason_WhenThePackageRefuses() {
		// Arrange
		Answer("{\"GetUserTaskSignatureResult\":{\"success\":false,\"errorMessage\":"
			+ "\"User task 'UsrNone' was not found. Search with list-user-tasks.\"}}");

		// Act
		Action act = () => _sut.Read("UsrNone");

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "the caller must not take a refusal for a task without parameters")
			.WithMessage("User task 'UsrNone' was not found. Search with list-user-tasks.");
	}

	[Test]
	[Description("A refusal without a reason still fails with a message.")]
	public void Read_ShouldSayThatItFailed_WhenThePackageGivesNoReason() {
		// Arrange
		Answer("{\"GetUserTaskSignatureResult\":{\"success\":false}}");

		// Act
		Action act = () => _sut.Read("UsrTask");

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "an empty message would read as nothing at all")
			.WithMessage("*gave no reason*");
	}

	[TestCase("")]
	[TestCase("{}")]
	[TestCase("[]")]
	[TestCase("\"a bare string\"")]
	[TestCase("{\"GetUserTaskSignatureResult\":null}")]
	[TestCase("{\"GetUserTaskSignatureResult\":{\"success\":\"maybe\"}}")]
	[TestCase("<html><title>Login</title></html>")]
	[Description("An answer that is not the one of the operation fails with one message and no parser details.")]
	public void Read_ShouldThrow_WhenTheAnswerIsNotASignature(string response) {
		// Arrange
		Answer(response);

		// Act
		Action act = () => _sut.Read("UsrTask");

		// Assert
		act.Should().Throw<InvalidOperationException>(because: "an unreadable answer is not a task without parameters")
			.WithMessage("GetUserTaskSignature returned an unexpected response.*");
	}
}
