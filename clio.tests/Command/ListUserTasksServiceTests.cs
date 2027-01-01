using Clio.Tests.Command.McpServer;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Clio.Command;
using Clio.Common;
using Clio.UserEnvironment;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>
/// HTTP-layer tests for <see cref="ListUserTasksService"/>: the resolved ListUserTasks route, the wrapped body
/// with and without a search, and each response branch. The command tests substitute the service, so
/// this is the only coverage of the actual clio→server contract for list-user-tasks.
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class ListUserTasksServiceTests {

	private const string Env = "sandbox";
	private const string ListUrl = "http://sandbox/0/rest/ProcessDesignService/ListUserTasks";

	private static ListUserTasksService CreateService(IApplicationClient client) {
		EnvironmentSettings env = new() { Uri = "http://sandbox", Login = "Supervisor", Password = "Supervisor" };
		ISettingsRepository settings = Substitute.For<ISettingsRepository>();
		settings.FindEnvironment(Env).Returns(env);
		IApplicationClientFactory factory = Substitute.For<IApplicationClientFactory>();
		factory.CreateEnvironmentClient(env).Returns(client);
		IServiceUrlBuilder urlBuilder = Substitute.For<IServiceUrlBuilder>();
		urlBuilder.Build(ServiceUrlBuilder.KnownRoute.ListUserTasks, env).Returns(ListUrl);
		return new ListUserTasksService(TargetEnvironments.Registered(settings), factory, urlBuilder, Substitute.For<ILogger>());
	}

	[Test]
	[Description("Posts an empty wrapped body to the resolved ListUserTasks route and projects the returned tasks (name + uid).")]
	public void GetUserTasks_ShouldPostToListRoute_AndProjectTasks_OnSuccess() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(ListUrl, Arg.Any<string>()).Returns(
			"{\"ListUserTasksResult\":{\"success\":true,\"userTasks\":[{\"name\":\"ActivityUserTask\",\"uid\":\"b5c726f2-af5b-4381-bac6-913074144308\"},{\"name\":\"ReadDataUserTask\",\"uid\":\"cb455b6f-78ff-4b1e-b241-c2bbc0b37e9f\"}]}}");
		ListUserTasksService service = CreateService(client);

		// Act
		IReadOnlyList<UserTaskInfoResult> tasks = service.GetUserTasks(Env);

		// Assert
		tasks.Select(t => t.Name).Should().Equal(
			new[] { "ActivityUserTask", "ReadDataUserTask" }, (actual, expected) => actual == expected,
			because: "the service projects the server's task list in order");
		client.Received(1).ExecutePostRequest(ListUrl, "{}");
	}

	[TestCase(null, "{}")]
	[TestCase("   ", "{}")]
	[TestCase(" create \"invoice\" ", null)]
	[Description("The words of a search travel in the wrapped request, and a call without them sends the body it always sent.")]
	public void GetUserTasks_ShouldSendTheSearch_OnlyWhenThereIsOne(string search, string expectedBody) {
		// Arrange
		string body = null;
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(ListUrl, Arg.Do<string>(text => body = text), Arg.Any<int>())
			.Returns("{\"ListUserTasksResult\":{\"success\":true,\"userTasks\":[]}}");

		// Act
		CreateService(client).GetUserTasks(Env, search);

		// Assert
		if (expectedBody is not null) {
			body.Should().Be(expectedBody, because: "an older package has no request argument to bind");
			return;
		}
		using JsonDocument sent = JsonDocument.Parse(body);
		sent.RootElement.GetProperty("request").GetProperty("search").GetString().Should().Be("create \"invoice\"",
			because: "the words travel as data, without the blanks around them");
	}

	[Test]
	[Description("The facts a search adds arrive, a fact that the environment left out stays unknown, and the request is bounded.")]
	public void GetUserTasks_ShouldProjectTheFacts_WhenTheSearchAddsThem() {
		// Arrange
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(ListUrl, Arg.Any<string>(), UserTaskSignatureService.RequestTimeoutMilliseconds).Returns(
			"{\"ListUserTasksResult\":{\"success\":true,\"userTasks\":[{\"name\":\"UsrInvoice\",\"uid\":\"u-1\",\"caption\":"
			+ "\"Create invoice\",\"packageName\":\"UsrBilling\",\"onPalette\":false},{\"name\":\"Old\",\"uid\":\"u-2\",\"onPalette\":true}]}}");

		// Act
		IReadOnlyList<UserTaskInfoResult> tasks = CreateService(client).GetUserTasks(Env, "invoice");

		// Assert
		tasks.Should().Equal([
			new UserTaskInfoResult("UsrInvoice", "u-1", "Create invoice", "UsrBilling", false),
			new UserTaskInfoResult("Old", "u-2", null, null, true)
		], because: "a missing caption or package must not turn into an empty one");
	}

	[Test]
	[Description("A package that does not know the search answers with the palette, without the palette flag. That answer is refused for a search and accepted for a call without one.")]
	public void GetUserTasks_ShouldRefuseThePalette_WhenItAnswersASearch() {
		// Arrange
		const string palette = "{\"ListUserTasksResult\":{\"success\":true,\"userTasks\":[{\"name\":\"ReadDataUserTask\",\"uid\":\"u-1\"}]}}";
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(ListUrl, Arg.Any<string>(), Arg.Any<int>()).Returns(palette);
		client.ExecutePostRequest(ListUrl, "{}").Returns(palette);
		ListUserTasksService service = CreateService(client);

		// Act
		Action search = () => service.GetUserTasks(Env, "invoice");
		IReadOnlyList<UserTaskInfoResult> plain = service.GetUserTasks(Env);

		// Assert
		search.Should().Throw<InvalidOperationException>(because: "the palette would pass for the tasks that were found")
			.WithMessage(ListUserTasksService.SearchIgnoredError);
		plain.Should().ContainSingle(because: "the palette never has the flag, so a plain call must not need it");
	}

	[Test]
	[Description("Surfaces the server's errorMessage when the ListUserTasks result reports success=false.")]
	public void GetUserTasks_ShouldThrowWithServerMessage_WhenSuccessFalse() {
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(ListUrl, Arg.Any<string>()).Returns(
			"{\"ListUserTasksResult\":{\"success\":false,\"errorMessage\":\"You don't have permission.\"}}");
		ListUserTasksService service = CreateService(client);

		Action act = () => service.GetUserTasks(Env);

		act.Should().Throw<InvalidOperationException>(because: "a server-reported failure must not be swallowed")
			.WithMessage("*You don't have permission*");
	}

	[Test]
	[Description("Throws a clear error when the response envelope has no ListUserTasksResult payload.")]
	public void GetUserTasks_ShouldThrow_WhenResponseShapeUnexpected() {
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(ListUrl, Arg.Any<string>()).Returns("{}");
		ListUserTasksService service = CreateService(client);

		Action act = () => service.GetUserTasks(Env);

		act.Should().Throw<InvalidOperationException>(because: "a missing result payload is an unexpected server response")
			.WithMessage("*unexpected response shape*");
	}

	[Test]
	[Description("Returns an empty list (not null) when the environment exposes no user tasks.")]
	public void GetUserTasks_ShouldReturnEmpty_WhenNoTasks() {
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		client.ExecutePostRequest(ListUrl, Arg.Any<string>()).Returns(
			"{\"ListUserTasksResult\":{\"success\":true,\"userTasks\":[]}}");
		ListUserTasksService service = CreateService(client);

		service.GetUserTasks(Env).Should().BeEmpty(because: "an empty palette projects to an empty list, not null");
	}

	[Test]
	[Description("Throws (without calling the server) when the target environment is not registered.")]
	public void GetUserTasks_ShouldThrow_WhenEnvironmentNotFound() {
		IOwnedApplicationClient client = Substitute.For<IOwnedApplicationClient>();
		ISettingsRepository settings = Substitute.For<ISettingsRepository>();
		settings.FindEnvironment(Env).Returns((EnvironmentSettings)null);
		var service = new ListUserTasksService(TargetEnvironments.Registered(settings),
			Substitute.For<IApplicationClientFactory>(), Substitute.For<IServiceUrlBuilder>(), Substitute.For<ILogger>());

		Action act = () => service.GetUserTasks(Env);

		act.Should().Throw<InvalidOperationException>(because: "an unknown environment cannot be targeted");
		client.DidNotReceiveWithAnyArgs().ExecutePostRequest(default, default);
	}
}
