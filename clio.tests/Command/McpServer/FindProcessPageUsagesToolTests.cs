using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clio.Command;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.Command.ProcessPageUsages;
using Clio.Common;
using FluentAssertions;
using ModelContextProtocol.Server;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[Category("Unit")]
[NonParallelizable]
[Property("Module", "McpServer")]
public sealed class FindProcessPageUsagesToolTests {

	private IProcessPageUsageFinder _finder;
	private IToolCommandResolver _resolver;
	private FindProcessPageUsagesTool _sut;

	[SetUp]
	public void SetUp() {
		_finder = Substitute.For<IProcessPageUsageFinder>();
		_resolver = Substitute.For<IToolCommandResolver>();
		_resolver.Resolve<FindProcessPageUsagesCommand>(Arg.Any<FindProcessPageUsagesOptions>())
			.Returns(new FindProcessPageUsagesCommand(_finder, ConsoleLogger.Instance));
		_sut = new FindProcessPageUsagesTool(
			new FindProcessPageUsagesCommand(Substitute.For<IProcessPageUsageFinder>(), ConsoleLogger.Instance),
			ConsoleLogger.Instance, _resolver);
	}

	[TearDown]
	public void TearDown() => ConsoleLogger.Instance.ClearMessages();

	[Test]
	[Description("The tool is declared read-only, non-destructive and idempotent under its public name.")]
	public void Find_ShouldBeDeclaredReadOnly_WhenDiscovered() {
		// Act
		McpServerToolAttribute attribute = typeof(FindProcessPageUsagesTool).GetMethod(nameof(FindProcessPageUsagesTool.Find))!
			.GetCustomAttributes(typeof(McpServerToolAttribute), false).Cast<McpServerToolAttribute>().Single();

		// Assert
		(attribute.Name, attribute.ReadOnly, attribute.Destructive, attribute.Idempotent).Should().Be(
			("find-process-page-usages", true, false, true), because: "the search only reads the site");
	}

	[Test]
	[Description("The arguments reach the command of the named environment, with the 45 second limit and a size limit.")]
	public void Find_ShouldRunInTheEnvironment_WhenArgumentsAreValid() {
		// Arrange
		ProcessPageUsageRequest request = null;
		_finder.Find(Arg.Do<ProcessPageUsageRequest>(value => request = value))
			.Returns(new ProcessPageUsageResult(true, Complete: true));

		// Act
		ProcessPageUsageResult result = _sut.Find(new FindProcessPageUsagesArgs("dev", ["UsrPage"], ["Contact"],
			["openEditPage"], "id", ActiveOnly: true));

		// Assert
		result.Success.Should().BeTrue(because: "the search ran");
		_resolver.Received(1).Resolve<FindProcessPageUsagesCommand>(
			Arg.Is<FindProcessPageUsagesOptions>(options => options.Environment == "dev"));
		request.Should().BeEquivalentTo(new {
			PageNames = new[] { "UsrPage" }, ObjectNames = new[] { "Contact" }, ElementTypes = new[] { "openEditPage" },
			ContinueFrom = "id", ActiveOnly = true, Budget = TimeSpan.FromSeconds(45)
		}, because: "a client gives up on a call after about a minute");
		ProcessPageUsageResult large = new(true, Notices: [new string('x', (int)McpResultSize.InlineReplyBudgetBytes)]);
		(request.Fits(result), request.Fits(large)).Should().Be((true, false),
			because: "a reply over the inline budget is continued in the next call");
	}

	[Test]
	[Description("Missing arguments, a missing environment and a misspelled argument are refused before the environment is resolved.")]
	public void Find_ShouldRefuse_WhenArgumentsAreNotUsable() {
		// Arrange
		FindProcessPageUsagesArgs misspelled = JsonSerializer.Deserialize<FindProcessPageUsagesArgs>(
			"""{ "environment-name": "dev", "element-types": ["openEditPage"], "pageNames": ["UsrPage"] }""");

		// Act
		ProcessPageUsageResult[] results = [
			_sut.Find(null), _sut.Find(new FindProcessPageUsagesArgs(" ", ["UsrPage"])), _sut.Find(misspelled)
		];

		// Assert
		results.Should().OnlyContain(result => !result.Success, because: "none of the calls is complete");
		results[1].Error.Should().Contain("environment-name", because: "the missing argument is named");
		results[2].Error.Should().Contain("pageNames", because: "a dropped filter would change what is searched");
		_resolver.DidNotReceive().Resolve<FindProcessPageUsagesCommand>(Arg.Any<FindProcessPageUsagesOptions>());
	}

	[Test]
	[Description("Errors and notices carry no host of the site.")]
	public void Find_ShouldRedact_WhenAMessageNamesTheSite() {
		// Arrange
		_finder.Find(Arg.Any<ProcessPageUsageRequest>()).Returns(
			_ => throw new InvalidOperationException("Empty response from https://secret.example.com/0/DataService"),
			_ => new ProcessPageUsageResult(true, Notices: ["read of https://secret.example.com/0/DataService failed"]));
		FindProcessPageUsagesArgs args = new("dev", ["UsrPage"]);

		// Act
		ProcessPageUsageResult failed = _sut.Find(args);
		ProcessPageUsageResult noticed = _sut.Find(args);

		// Assert
		failed.Success.Should().BeFalse(because: "the search failed");
		failed.Error.Should().NotContain("secret.example.com", because: "the reply is kept in a transcript");
		noticed.Notices.Single().Should().NotContain("secret.example.com", because: "a notice is no different");
	}

	[Test]
	[Description("The reply uses the documented names, leaves out empty optional fields and keeps an unknown writable as null.")]
	public void Result_ShouldUseDocumentedNames_WhenSerialized() {
		// Arrange
		ProcessPageUsageResult result = new(true, Usages: [
			new ProcessPageUsage("process", "UsrProcess", "Caption", Guid.Empty, null, "unknown", null, "UsrPackage", null, [
				new ProcessPageStep("Step1", Guid.Empty, "userQuestion", "process", null, "exact", "Page", null, "classic",
					null, null, null, true)
			])
		]);

		// Act: the server leaves out null fields
		JsonElement usage = JsonSerializer.SerializeToElement(result,
			new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull }).GetProperty("usages")[0];

		// Assert
		usage.EnumerateObject().Select(property => property.Name).Should().Equal(
			["kind", "code", "caption", "uid", "version", "active-version", "enabled", "package", "writable", "steps"],
			because: "a null enabled or writable means not known, so it must be visible");
		usage.GetProperty("steps")[0].EnumerateObject().Select(property => property.Name).Should().Equal(
			["name", "uid", "type", "container", "match", "page", "page-ui-type", "has-result-branches"],
			because: "an absent optional field costs no tokens");
	}
}
