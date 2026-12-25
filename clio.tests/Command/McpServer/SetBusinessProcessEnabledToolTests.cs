using System;
using System.Linq;
using System.Text.Json;
using Clio.Command;
using Clio.Command.McpServer.Tools;
using Clio.Command.McpServer.Tools.ProcessDesigner;
using Clio.Command.ProcessModel;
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
public sealed class SetBusinessProcessEnabledToolTests {

	private IProcessEnabledService _service;
	private IToolCommandResolver _resolver;
	private SetBusinessProcessEnabledTool _sut;

	[SetUp]
	public void SetUp() {
		_service = Substitute.For<IProcessEnabledService>();
		_resolver = Substitute.For<IToolCommandResolver>();
		_resolver.Resolve<SetBusinessProcessEnabledCommand>(Arg.Any<SetBusinessProcessEnabledOptions>())
			.Returns(new SetBusinessProcessEnabledCommand(_service, ConsoleLogger.Instance));
		_sut = new SetBusinessProcessEnabledTool(
			new SetBusinessProcessEnabledCommand(Substitute.For<IProcessEnabledService>(), ConsoleLogger.Instance),
			ConsoleLogger.Instance, _resolver);
		ConsoleLogger.Instance.ClearMessages();
	}

	[TearDown]
	public void TearDown() => ConsoleLogger.Instance.ClearMessages();

	[Test]
	[Description("The tool is declared destructive and idempotent under its public name.")]
	public void SetEnabled_ShouldBeDeclaredDestructive_WhenDiscovered() {
		// Act
		McpServerToolAttribute attribute = typeof(SetBusinessProcessEnabledTool)
			.GetMethod(nameof(SetBusinessProcessEnabledTool.SetEnabled))!
			.GetCustomAttributes(typeof(McpServerToolAttribute), false).Cast<McpServerToolAttribute>().Single();

		// Assert
		(attribute.Name, attribute.ReadOnly, attribute.Destructive, attribute.Idempotent).Should().Be(
			("set-business-process-enabled", false, true, true),
			because: "the switch changes what runs for every user, and a repeated call changes nothing");
	}

	[TestCase(true, "UsrOrder", null)]
	[TestCase(false, null, "22222222-2222-4222-8222-222222222222")]
	[Description("The arguments reach the command of the named environment.")]
	public void SetEnabled_ShouldRunInTheEnvironment_WhenArgumentsAreValid(bool enabled, string name, string uid) {
		// Arrange
		_service.SetEnabled(new ProcessIdentity(name, uid, null), enabled)
			.Returns(new ProcessEnabledResult("UsrOrder", Guid.NewGuid(), true));

		// Act
		CommandExecutionResult result = _sut.SetEnabled(new SetBusinessProcessEnabledArgs("dev", enabled, name, uid));

		// Assert
		result.ExitCode.Should().Be(0, because: "the environment confirmed the state");
		_resolver.Received(1).Resolve<SetBusinessProcessEnabledCommand>(
			Arg.Is<SetBusinessProcessEnabledOptions>(options => options.Environment == "dev"));
	}

	[Test]
	[Description("A call without arguments, environment or enabled, and a misspelled argument, change nothing.")]
	public void SetEnabled_ShouldRefuse_WhenArgumentsAreNotUsable() {
		// Arrange
		SetBusinessProcessEnabledArgs misspelled = JsonSerializer.Deserialize<SetBusinessProcessEnabledArgs>(
			"""{ "environment-name": "dev", "process-name": "UsrOrder", "enabled": true, "enable": false }""");

		// Act
		CommandExecutionResult[] results = [
			_sut.SetEnabled(null),
			_sut.SetEnabled(new SetBusinessProcessEnabledArgs(" ", true, "UsrOrder")),
			_sut.SetEnabled(misspelled),
			_sut.SetEnabled(new SetBusinessProcessEnabledArgs("dev", null, "UsrOrder"))
		];

		// Assert
		results.Should().OnlyContain(result => result.ExitCode != 0, because: "none of the calls is complete");
		_service.ReceivedCalls().Should().BeEmpty(because: "a missing or misspelled value is never guessed");
	}
}
