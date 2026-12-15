using System;
using System.Collections.Generic;
using Clio.Command;
using Clio.Command.RuntimeVerification;
using Clio.Common;
using FluentAssertions;
using Newtonsoft.Json.Linq;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.RuntimeVerification;

/// <summary>The list-pages lookup behind page-smoke's mode: an exact name, a bounded row count, and a form fallback when the query fails.</summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class PageSmokeModeResolverTests {

	private static JObject Row(string name, string parent) => new() {
		["Name"] = name,
		["UId"] = Guid.NewGuid().ToString(),
		["PackageName"] = "UsrPackage",
		["ParentSchemaName"] = parent
	};

	private static IApplicationClient DataServiceAnswers(JObject response) {
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(response.ToString());
		return applicationClient;
	}

	private static bool RequestsRows(string body, int rowCount) {
		JToken token = JObject.Parse(body).SelectToken("$..rowCount");
		return token is not null && token.Value<int>() == rowCount;
	}

	private static PageSmokeModeResolver ResolverOver(IApplicationClient applicationClient) {
		IServiceUrlBuilder serviceUrlBuilder = Substitute.For<IServiceUrlBuilder>();
		serviceUrlBuilder.Build("/DataService/json/SyncReply/SelectQuery")
			.Returns("http://test/DataService/json/SyncReply/SelectQuery");
		return new PageSmokeModeResolver(new PageListCommand(applicationClient, serviceUrlBuilder, Substitute.For<ILogger>()));
	}

	[Test]
	[Description("A page is decided by its exact name: a longer name that contains it is dropped, and the exact row decides the mode.")]
	public void Resolve_Should_Decide_From_The_Exact_Name_Only() {
		// Arrange
		JObject response = new() {
			["success"] = true,
			["rows"] = new JArray {
				Row("ConfActivityLog_ListPage_Copy", "BaseFormPageTemplate"),
				Row("ConfActivityLog_ListPage", "ListPageV3Template")
			}
		};
		PageSmokeModeResolver resolver = ResolverOver(DataServiceAnswers(response));

		// Act
		PageSmokeModeDecision decision = resolver.Resolve("ConfActivityLog_ListPage");

		// Assert
		decision.Mode.Should().Be(PageSmokeModes.List, because: "the exact row is built on a list template");
		decision.Warning.Should().BeNull(because: "the mode was read from the page");
	}

	[Test]
	[Description("The lookup asks for the page's name with a limit of 200 rows, so a long list of same-named overrides cannot make the query unbounded.")]
	public void Resolve_Should_Ask_For_The_Name_With_A_Limit_Of_200_Rows() {
		// Arrange
		IApplicationClient applicationClient = DataServiceAnswers(new JObject { ["success"] = true, ["rows"] = new JArray() });
		PageSmokeModeResolver resolver = ResolverOver(applicationClient);

		// Act
		resolver.Resolve("ConfActivityLog_ListPage");

		// Assert
		applicationClient.Received(1).ExecutePostRequest(
			Arg.Any<string>(),
			Arg.Is<string>(body => body.Contains("ConfActivityLog_ListPage")
				&& RequestsRows(body, 200)),
			Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}

	[Test]
	[Description("When the list-pages query fails, the page opens as a form page and the warning says the mode could not be read and why.")]
	public void Resolve_Should_Open_As_A_Form_And_Warn_When_The_Query_Fails() {
		// Arrange
		PageSmokeModeResolver resolver = ResolverOver(DataServiceAnswers(new JObject { ["success"] = false }));

		// Act
		PageSmokeModeDecision decision = resolver.Resolve("ConfActivityLog_ListPage");

		// Assert
		decision.Mode.Should().Be(PageSmokeModes.Form, because: "the mode is unknown, so the existing form path is kept");
		decision.Warning.Should().Be(
			"Could not read page 'ConfActivityLog_ListPage' to tell its mode (Query failed); it is opened as a form page.",
			because: "the caller must be told the mode was a fallback and why");
	}

	[Test]
	[Description("A page the environment does not list opens as a form page, and the warning says it was not found.")]
	public void Resolve_Should_Open_As_A_Form_When_The_Page_Is_Not_Listed() {
		// Arrange
		PageSmokeModeResolver resolver = ResolverOver(DataServiceAnswers(new JObject { ["success"] = true, ["rows"] = new JArray() }));

		// Act
		PageSmokeModeDecision decision = resolver.Resolve("Missing_ListPage");

		// Assert
		decision.Mode.Should().Be(PageSmokeModes.Form, because: "without a row there is no list template to find");
		decision.Warning.Should().Be(
			"Page 'Missing_ListPage' was not found on the environment; it is opened as a form page.",
			because: "the caller must be told the mode was a fallback");
	}
}
