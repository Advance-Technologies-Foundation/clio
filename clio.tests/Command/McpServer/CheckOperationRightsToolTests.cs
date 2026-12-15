using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.Json;
using Clio.Command.McpServer.Tools;
using Clio.Command.Rights;
using Clio.Common;
using FluentAssertions;
using ModelContextProtocol.Server;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

[TestFixture]
[NonParallelizable]
[Property("Module", "McpServer")]
[Category("Unit")]
public class CheckOperationRightsToolTests {

	[Test]
	[Description("check-operation-rights is published as a read-only, non-destructive, idempotent, closed-world tool.")]
	public void CheckOperationRightsTool_ShouldDeclareReadOnlySafetyFlags() {
		// Arrange & Act
		McpServerToolAttribute attribute = (McpServerToolAttribute)typeof(CheckOperationRightsTool)
			.GetMethod(nameof(CheckOperationRightsTool.CheckOperationRights))!
			.GetCustomAttributes(typeof(McpServerToolAttribute), false)
			.Single();
		object[] required = typeof(CheckOperationRightsTool)
			.GetMethod(nameof(CheckOperationRightsTool.CheckOperationRights))!
			.GetParameters()[0]
			.GetCustomAttributes(typeof(RequiredAttribute), false);

		// Assert
		attribute.Name.Should().Be("check-operation-rights");
		attribute.ReadOnly.Should().BeTrue(because: "the tool only reads RightsService");
		attribute.Destructive.Should().BeFalse();
		attribute.Idempotent.Should().BeTrue();
		attribute.OpenWorld.Should().BeFalse();
		required.Should().NotBeEmpty(because: "an omitted args object fails with a structured error");
	}

	[Test]
	[Description("Answers each named code with the site's verdict, in the order named, for the requested environment.")]
	public void CheckOperationRights_ShouldReportEachCode() {
		// Arrange
		(CheckOperationRightsTool tool, IToolCommandResolver resolver, ICreatioRightsClient rights) = CreateTool();
		rights.GetCanExecuteOperationOrThrow("CanManageSolution", Arg.Any<CreatioRequestOptions>()).Returns(true);
		rights.GetCanExecuteOperationOrThrow("CanManageProcessDesign", Arg.Any<CreatioRequestOptions>()).Returns(false);

		// Act
		OperationRightsResult result = tool.CheckOperationRights(new CheckOperationRightsArgs("dev",
			["CanManageSolution", "CanManageProcessDesign"]));

		// Assert
		result.Success.Should().BeTrue();
		result.Operations.Should().Equal(new Dictionary<string, bool> {
			["CanManageSolution"] = true,
			["CanManageProcessDesign"] = false
		});
		result.Error.Should().BeNull();
		resolver.Received(1).Resolve<CheckOperationRightsCommand>(Arg.Is<EnvironmentOptions>(options =>
			options.Environment == "dev"));
	}

	[Test]
	[Description("A code named twice is asked about once and answered once.")]
	public void CheckOperationRights_ShouldAskOnce_WhenACodeIsNamedTwice() {
		// Arrange
		(CheckOperationRightsTool tool, IToolCommandResolver _, ICreatioRightsClient rights) = CreateTool();
		rights.GetCanExecuteOperationOrThrow("CanManageSolution", Arg.Any<CreatioRequestOptions>()).Returns(true);

		// Act
		OperationRightsResult result = tool.CheckOperationRights(new CheckOperationRightsArgs("dev",
			["CanManageSolution", "CanManageSolution"]));

		// Assert
		result.Operations.Should().ContainSingle();
		rights.Received(1).GetCanExecuteOperationOrThrow("CanManageSolution", Arg.Any<CreatioRequestOptions>());
	}

	[TestCase(null, "codes is required", TestName = "CheckOperationRights_ShouldRefuse_WhenCodesAreMissing")]
	[TestCase("", "Not a system operation code: ''", TestName = "CheckOperationRights_ShouldRefuse_AnEmptyCode")]
	[TestCase("1CanManage", "Not a system operation code: '1CanManage'", TestName = "CheckOperationRights_ShouldRefuse_ACodeStartingWithADigit")]
	[TestCase("Can Manage", "Not a system operation code: 'Can Manage'", TestName = "CheckOperationRights_ShouldRefuse_ACodeWithASpace")]
	[TestCase("Can';--", "Not a system operation code: 'Can';--'", TestName = "CheckOperationRights_ShouldRefuse_ACodeWithPunctuation")]
	[TestCase("C", "Not a system operation code: 'C'", TestName = "CheckOperationRights_ShouldRefuse_AOneLetterCode")]
	[Description("A missing or malformed code is refused in plain words before the site is asked.")]
	public void CheckOperationRights_ShouldRefuseAnInvalidCode(string? code, string expected) {
		// Arrange
		(CheckOperationRightsTool tool, IToolCommandResolver resolver, ICreatioRightsClient rights) = CreateTool();

		// Act
		OperationRightsResult result = tool.CheckOperationRights(
			new CheckOperationRightsArgs("dev", code is null ? null : [code]));

		// Assert
		result.Success.Should().BeFalse();
		result.Error.Should().Contain(expected);
		result.Operations.Should().BeNull();
		resolver.DidNotReceive().Resolve<CheckOperationRightsCommand>(Arg.Any<EnvironmentOptions>());
		rights.DidNotReceiveWithAnyArgs().GetCanExecuteOperationOrThrow(default!, default!);
	}

	[Test]
	[Description("More than 20 codes, an over-long code or an empty list is refused before the site is asked.")]
	public void CheckOperationRights_ShouldRefuse_OutOfBoundLists() {
		// Arrange
		(CheckOperationRightsTool tool, IToolCommandResolver resolver, ICreatioRightsClient _) = CreateTool();
		string[] tooMany = Enumerable.Range(1, 21).Select(index => $"CanOp{index}").ToArray();

		// Act
		OperationRightsResult many = tool.CheckOperationRights(new CheckOperationRightsArgs("dev", tooMany));
		OperationRightsResult longCode = tool.CheckOperationRights(new CheckOperationRightsArgs("dev",
			["C" + new string('a', 64)]));
		OperationRightsResult none = tool.CheckOperationRights(new CheckOperationRightsArgs("dev", []));

		// Assert
		many.Error.Should().Be("codes names 21 operations; ask about at most 20 in one call.");
		longCode.Error.Should().StartWith("Not a system operation code: 'Caaaa").And.Contain("…");
		none.Error.Should().StartWith("codes is required");
		resolver.DidNotReceive().Resolve<CheckOperationRightsCommand>(Arg.Any<EnvironmentOptions>());
	}

	[Test]
	[Description("A 64-character code, the longest allowed, is asked about.")]
	public void CheckOperationRights_ShouldAsk_ALongestValidCode() {
		// Arrange
		(CheckOperationRightsTool tool, IToolCommandResolver _, ICreatioRightsClient rights) = CreateTool();
		string code = "C" + new string('a', 63);

		// Act
		OperationRightsResult result = tool.CheckOperationRights(new CheckOperationRightsArgs("dev", [code]));

		// Assert
		result.Success.Should().BeTrue();
		rights.Received(1).GetCanExecuteOperationOrThrow(code, Arg.Any<CreatioRequestOptions>());
	}

	[Test]
	[Description("An empty environment name is refused without resolving the command.")]
	public void CheckOperationRights_ShouldRefuse_WhenEnvironmentNameIsEmpty() {
		// Arrange
		(CheckOperationRightsTool tool, IToolCommandResolver resolver, ICreatioRightsClient _) = CreateTool();

		// Act
		OperationRightsResult result = tool.CheckOperationRights(new CheckOperationRightsArgs(" ", ["CanManageSolution"]));

		// Assert
		result.Success.Should().BeFalse();
		result.Error.Should().Be("environment-name is required and cannot be empty.");
		resolver.DidNotReceive().Resolve<CheckOperationRightsCommand>(Arg.Any<EnvironmentOptions>());
	}

	[Test]
	[Description("A site error reaches the caller as a structured failure, not an exception.")]
	public void CheckOperationRights_ShouldReturnFailure_WhenTheSiteFails() {
		// Arrange
		(CheckOperationRightsTool tool, IToolCommandResolver _, ICreatioRightsClient rights) = CreateTool();
		rights.GetCanExecuteOperationOrThrow(Arg.Any<string>(), Arg.Any<CreatioRequestOptions>())
			.Returns(_ => throw new InvalidOperationException("Unexpected response from RightsService: 401"));

		// Act
		OperationRightsResult result = tool.CheckOperationRights(new CheckOperationRightsArgs("dev", ["CanManageSolution"]));

		// Assert
		result.Success.Should().BeFalse();
		result.Error.Should().Contain("RightsService");
		result.Operations.Should().BeNull();
	}

	[TestCase("{\"Message\":\"boom\"}")]
	[TestCase("null")]
	[TestCase("{\"GetCanExecuteOperationResult\":null}")]
	[Description("A site error body, which the transport passes on for a non-2xx status, is a failure with no operations, never a false right.")]
	public void CheckOperationRights_ShouldFail_WhenTheRealClientGetsNoAnswer(string reply) {
		// Arrange
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		applicationClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(reply);
		CreatioRightsClient client = new(applicationClient,
			new ServiceUrlBuilder(new EnvironmentSettings { Uri = "http://localhost" }));
		(CheckOperationRightsTool tool, IToolCommandResolver _, ICreatioRightsClient _) = CreateTool(client);

		// Act
		OperationRightsResult result = tool.CheckOperationRights(new CheckOperationRightsArgs("dev", ["CanManageSolution"]));

		// Assert
		JsonSerializer.Serialize(result).Should().Be(JsonSerializer.Serialize(new {
			success = false,
			error = "The response from [redacted-uri] carries no answer: "
				+ reply
		}));
	}

	[Test]
	[Description("The failure payload is { success, error }, with no operations key.")]
	public void CheckOperationRights_ShouldSerializeTheFailureShape() {
		// Arrange
		(CheckOperationRightsTool tool, IToolCommandResolver _, ICreatioRightsClient rights) = CreateTool();
		rights.GetCanExecuteOperationOrThrow(Arg.Any<string>(), Arg.Any<CreatioRequestOptions>())
			.Returns(_ => throw new InvalidOperationException("The site did not answer."));

		// Act
		string json = JsonSerializer.Serialize(
			tool.CheckOperationRights(new CheckOperationRightsArgs("dev", ["CanManageSolution"])));

		// Assert
		json.Should().Be("{\"success\":false,\"error\":\"The site did not answer.\"}");
	}

	[Test]
	[Description("Two codes come back in the order named, which a dictionary comparison would not check.")]
	public void CheckOperationRights_ShouldKeepTheOrderNamed() {
		// Arrange
		(CheckOperationRightsTool tool, IToolCommandResolver _, ICreatioRightsClient rights) = CreateTool();
		rights.GetCanExecuteOperationOrThrow("CanManageSolution", Arg.Any<CreatioRequestOptions>()).Returns(true);
		rights.GetCanExecuteOperationOrThrow("CanManageProcessDesign", Arg.Any<CreatioRequestOptions>()).Returns(false);

		// Act
		string json = JsonSerializer.Serialize(tool.CheckOperationRights(
			new CheckOperationRightsArgs("dev", ["CanManageSolution", "CanManageProcessDesign"])));

		// Assert
		json.Should().Be("{\"success\":true,\"operations\":{\"CanManageSolution\":true,\"CanManageProcessDesign\":false}}");
	}

	[Test]
	[Description("Codes that differ only in case are separate questions, because the site matches codes case-sensitively.")]
	public void CheckOperationRights_ShouldAskEachSpelling_ForCodesThatDifferOnlyInCase() {
		// Arrange
		(CheckOperationRightsTool tool, IToolCommandResolver _, ICreatioRightsClient rights) = CreateTool();
		rights.GetCanExecuteOperationOrThrow("CanManageSolution", Arg.Any<CreatioRequestOptions>()).Returns(true);
		rights.GetCanExecuteOperationOrThrow("canManageSolution", Arg.Any<CreatioRequestOptions>()).Returns(false);

		// Act
		string json = JsonSerializer.Serialize(tool.CheckOperationRights(
			new CheckOperationRightsArgs("dev", ["CanManageSolution", "canManageSolution"])));

		// Assert
		json.Should().Be("{\"success\":true,\"operations\":{\"CanManageSolution\":true,\"canManageSolution\":false}}");
		rights.ReceivedWithAnyArgs(2).GetCanExecuteOperationOrThrow(default!, default!);
	}

	[Test]
	[Description("The codes share one 100-second deadline: once a slow site has used it up, the next code is not asked and the call answers success:false in time, instead of outliving the parent's kill of the worker.")]
	public void CheckOperationRights_ShouldFail_WhenTheCallDeadlineIsSpent() {
		// Arrange
		SteppingClock clock = new();
		IApplicationClient applicationClient = Substitute.For<IApplicationClient>();
		List<int> timeouts = [];
		applicationClient.ExecutePostRequest(Arg.Any<string>(), Arg.Any<string>(),
				Arg.Any<int>(), Arg.Any<int>(), Arg.Any<int>())
			.Returns(call => {
				timeouts.Add(call.ArgAt<int>(2));
				clock.Advance(TimeSpan.FromSeconds(60));
				return "{\"GetCanExecuteOperationResult\":true}";
			});
		CreatioRightsClient client = new(applicationClient,
			new ServiceUrlBuilder(new EnvironmentSettings { Uri = "http://localhost" }));
		(CheckOperationRightsTool tool, IToolCommandResolver _, ICreatioRightsClient _) = CreateTool(client, clock);

		// Act
		OperationRightsResult result = tool.CheckOperationRights(
			new CheckOperationRightsArgs("dev", ["CanDo1", "CanDo2", "CanDo3"]));

		// Assert
		result.Success.Should().BeFalse(because: "the third code would start after the 100-second budget");
		result.Operations.Should().BeNull();
		result.Error.Should().Contain("time limit of 100 s is spent");
		timeouts.Should().Equal([100_000, 40_000],
			because: "each request's timeout is cut to what is left of the call's budget");
	}

	[Test]
	[Description("Exactly 20 codes is the most one call may ask about, and it is accepted.")]
	public void CheckOperationRights_ShouldAccept20Codes() {
		// Arrange
		(CheckOperationRightsTool tool, IToolCommandResolver _, ICreatioRightsClient rights) = CreateTool();
		rights.GetCanExecuteOperationOrThrow(Arg.Any<string>(), Arg.Any<CreatioRequestOptions>()).Returns(false);
		string[] codes = Enumerable.Range(1, 20).Select(index => $"CanDo{index}").ToArray();

		// Act
		OperationRightsResult result = tool.CheckOperationRights(new CheckOperationRightsArgs("dev", codes));

		// Assert
		result.Success.Should().BeTrue();
		result.Operations!.Keys.Should().Equal(codes);
	}

	[TestCase("CanManageSolution\n")]
	[TestCase("CanManageSolution\r\n")]
	[TestCase("\nCanManageSolution")]
	[Description("A code with a line break before or after it is refused, though .NET's $ alone would match before a final line break.")]
	public void CheckOperationRights_ShouldRefuseACodeWithALineBreak(string code) {
		// Arrange
		(CheckOperationRightsTool tool, IToolCommandResolver resolver, ICreatioRightsClient rights) = CreateTool();

		// Act
		OperationRightsResult result = tool.CheckOperationRights(new CheckOperationRightsArgs("dev", [code]));

		// Assert
		result.Success.Should().BeFalse();
		result.Error.Should().StartWith("Not a system operation code:");
		rights.DidNotReceiveWithAnyArgs().GetCanExecuteOperationOrThrow(default!, default!);
	}

	[Test]
	[Description("The success payload is { success, operations } with the codes as keys, exactly as the description names it.")]
	public void CheckOperationRights_ShouldSerializeTheDocumentedShape() {
		// Arrange
		(CheckOperationRightsTool tool, IToolCommandResolver _, ICreatioRightsClient rights) = CreateTool();
		rights.GetCanExecuteOperationOrThrow("CanManageSolution", Arg.Any<CreatioRequestOptions>()).Returns(true);

		// Act
		string json = JsonSerializer.Serialize(
			tool.CheckOperationRights(new CheckOperationRightsArgs("dev", ["CanManageSolution"])));

		// Assert
		json.Should().Be("{\"success\":true,\"operations\":{\"CanManageSolution\":true}}");
	}

	[Test]
	[Description("The container builds the tool and its command.")]
	public void CheckOperationRights_ShouldBeRegistered() {
		// Arrange
		IServiceProvider container = new BindingsModule().Register(new EnvironmentSettings {
			Uri = "https://tenant-a.creatio.example.com", Login = "Supervisor", Password = "Supervisor"
		});

		// Act
		object? tool = container.GetService(typeof(CheckOperationRightsTool));

		// Assert
		tool.Should().NotBeNull(because: "the MCP server builds the tool from the container");
	}

	private static (CheckOperationRightsTool tool, IToolCommandResolver resolver, ICreatioRightsClient rights)
		CreateTool(ICreatioRightsClient? client = null, TimeProvider? clock = null) {
		ICreatioRightsClient rights = client ?? Substitute.For<ICreatioRightsClient>();
		CheckOperationRightsCommand resolvedCommand = new(rights, Substitute.For<ILogger>(), clock);
		CheckOperationRightsCommand defaultCommand = new(Substitute.For<ICreatioRightsClient>(), Substitute.For<ILogger>());
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		resolver.Resolve<CheckOperationRightsCommand>(Arg.Any<EnvironmentOptions>()).Returns(resolvedCommand);
		resolver.Resolve<ICreatioVersionChecker>(Arg.Any<EnvironmentOptions>())
			.Returns(Substitute.For<ICreatioVersionChecker>());
		CheckOperationRightsTool tool = new(defaultCommand, Substitute.For<ILogger>(), resolver);
		return (tool, resolver, rights);
	}

	private sealed class SteppingClock : TimeProvider {
		private long _ticks;

		public void Advance(TimeSpan by) => _ticks += by.Ticks;

		public override long GetTimestamp() => _ticks;

		public override long TimestampFrequency => TimeSpan.TicksPerSecond;
	}
}
