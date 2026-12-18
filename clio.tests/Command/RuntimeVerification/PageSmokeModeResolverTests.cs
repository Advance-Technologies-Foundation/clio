using System;
using System.Collections.Generic;
using Clio.Command;
using Clio.Command.RuntimeVerification;
using Clio.Common;
using FluentAssertions;
using Newtonsoft.Json.Linq;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command.RuntimeVerification;

/// <summary>The list-pages lookup behind page-smoke's mode: an exact name, a bounded row count, redacted errors and a form fallback when the query fails.</summary>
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

	// A list-pages service that answers each query with the rows whose name the searched text contains, up to the requested row count, as its "contains" search does.
	private static IApplicationClient ServerKnowing(params JObject[] pages) {
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(call => {
				string body = call.ArgAt<string>(1);
					JObject query = JObject.Parse(body);
					string searched = (string)query.SelectToken("filters.items.Name.rightExpression.parameter.value");
					if (string.IsNullOrEmpty(searched)) {
						throw new InvalidOperationException("the list-pages query carries no searched name at the expected path");
					}
					int rowCount = query.Value<int>("rowCount");
				JArray matches = new();
				foreach (JObject page in pages) {
					if (((string)page["Name"]).Contains(searched, StringComparison.OrdinalIgnoreCase) && matches.Count < rowCount) {
						matches.Add((JObject)page.DeepClone());
					}
				}
				return new JObject { ["success"] = true, ["rows"] = matches }.ToString();
			});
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
	[Description("A page is decided by its exact name: a longer name that contains it is dropped even when it is built on a list template, so the exact form row decides.")]
	public void Resolve_Should_Decide_From_The_Exact_Name_Only() {
		// Arrange
		JObject response = new() {
			["success"] = true,
			["rows"] = new JArray {
				Row("ConfActivityLog_ListPage_Copy", "ListPageV3Template"),
				Row("ConfActivityLog_ListPage", "BaseFormPageTemplate")
			}
		};
		PageSmokeModeResolver resolver = ResolverOver(DataServiceAnswers(response));

		// Act
		PageSmokeModeDecision decision = resolver.Resolve("ConfActivityLog_ListPage");

		// Assert
		decision.Mode.Should().Be(PageSmokeModes.Form, because: "the exact row is built on a form template; the longer list-template row is another page");
		decision.Warning.Should().BeNull(because: "the mode was read from the page");
	}

	[Test]
	[Description("A named parent is looked up through the same list-pages query, so a page built on a named base that is built on a list template is a list page.")]
	public void Resolve_Should_Follow_A_Named_Parent_Through_The_Lookup() {
		// Arrange
		PageSmokeModeResolver resolver = ResolverOver(ServerKnowing(
			Row("UsrOrders_ListPage", "UsrBaseOrders_ListPage"),
			Row("UsrBaseOrders_ListPage", "ListPageV3Template")));

		// Act
		PageSmokeModeDecision decision = resolver.Resolve("UsrOrders_ListPage");

		// Assert
		decision.Mode.Should().Be(PageSmokeModes.List, because: "the named parent, read through the lookup, is built on a list template");
		decision.Warning.Should().BeNull(because: "the mode was read from the chain");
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
	[Description("A lookup error that carries a credential is redacted before it reaches the warning, so the page warning never shows the password or the host.")]
	public void Resolve_Should_Redact_Credentials_From_A_Lookup_Error() {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		applicationClient.ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Throws(new InvalidOperationException("Unable to reach https://svc:s3cr3t@db.internal/DataService"));
		PageSmokeModeResolver resolver = ResolverOver(applicationClient);

		// Act
		PageSmokeModeDecision decision = resolver.Resolve("ConfActivityLog_ListPage");

		// Assert
		decision.Mode.Should().Be(PageSmokeModes.Form, because: "the mode is unknown, so the existing form path is kept");
		decision.Warning.Should().Contain("[redacted-uri]", because: "the reason is kept, with the credential-bearing URI replaced");
		decision.Warning.Should().NotContain("s3cr3t", because: "the password must never reach the warning");
		decision.Warning.Should().NotContain("db.internal", because: "the host behind the credential must not reach the warning either");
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

	[Test]
	[Description("The mode lookup asks list-pages for the exact name, so a substring match that pushes the page out of the row limit cannot hide it.")]
	public void Resolve_Should_Query_The_Exact_Name() {
		// Arrange
		string sentBody = null;
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		applicationClient.ExecutePostRequest(
				Arg.Any<string>(), Arg.Do<string>(sent => sentBody = sent), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(new JObject { ["success"] = true, ["rows"] = new JArray() }.ToString());
		PageSmokeModeResolver resolver = ResolverOver(applicationClient);

		// Act
		resolver.Resolve("UsrOrders_FormPage");

		// Assert
		int comparison = JObject.Parse(sentBody).SelectToken("filters.items.Name.comparisonType").Value<int>();
		comparison.Should().Be(3, because: "an equality comparison matches only the page itself, never a longer name that contains it");
	}

	[Test]
	[Description("A page built on a Freedom UI record template is a form page, and the lookup does not walk on past that template: one query is enough.")]
	public void Resolve_Should_Not_Walk_Past_A_Record_Template() {
		// Arrange
		IApplicationClient applicationClient = ServerKnowing(Row("UsrOrders_FormPage", "PageWithTabsFreedomTemplate"));
		PageSmokeModeResolver resolver = ResolverOver(applicationClient);

		// Act
		PageSmokeModeDecision decision = resolver.Resolve("UsrOrders_FormPage");

		// Assert
		decision.Mode.Should().Be(PageSmokeModes.Form, because: "a record template is not a list template");
		applicationClient.Received(1).ExecutePostRequest(
			Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>());
	}
}
