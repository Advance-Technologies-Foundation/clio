using System;
using System.Text.Json;
using Clio.Command;
using Clio.Common;
using CommandLine;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ClearExtensions;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Property("Module", "Command")]
public sealed class GetUserTaskSignatureCommandTests : BaseCommandTests<GetUserTaskSignatureOptions> {

	private readonly IUserTaskSignatureService _service = Substitute.For<IUserTaskSignatureService>();
	private readonly ILogger _logger = Substitute.For<ILogger>();
	private GetUserTaskSignatureCommand _sut;

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		base.AdditionalRegistrations(containerBuilder);
		containerBuilder.AddSingleton(_service);
		containerBuilder.AddSingleton(_logger);
	}

	public override void Setup() {
		base.Setup();
		_sut = Container.GetRequiredService<GetUserTaskSignatureCommand>();
	}

	public override void TearDown() {
		_service.ClearSubstitute();
		_logger.ClearSubstitute();
		base.TearDown();
	}

	[Test]
	[Description("The signature is written as one line of JSON: a false flag is stated, a member with nothing to say is left out, and text in another alphabet stays readable.")]
	public void Execute_ShouldWriteCompactJson_WhenTheTaskIsRead() {
		// Arrange
		_service.Read("UsrTask").Returns(new UserTaskSignature {
			Name = "UsrTask", UId = "u", Caption = "Создать счёт", ClassLoaded = false,
			Parameters = [new UserTaskSignatureParameter { Name = "Amount", Type = "Money", Direction = "In" }]
		});
		string output = null;
		_logger.WriteInfo(Arg.Do<string>(text => output = text));

		// Act
		int exitCode = _sut.Execute(new GetUserTaskSignatureOptions { UserTaskName = " UsrTask " });

		// Assert
		exitCode.Should().Be(0, because: "the task was read, and the spaces around its name are not part of it");
		output.Should().NotContain("\n", because: "the reply is encoded once more on its way to an agent");
		output.Should().Contain("Создать счёт", because: "an escaped caption costs an agent many times its size");
		using JsonDocument json = JsonDocument.Parse(output);
		JsonElement root = json.RootElement;
		root.GetProperty("classLoaded").GetBoolean().Should().BeFalse(because: "'not loaded' is the finding, not an absence");
		root.GetProperty("deprecated").GetBoolean().Should().BeFalse(because: "a plain flag is always stated");
		root.TryGetProperty("useInstead", out _).Should().BeFalse(because: "a member with nothing to say is left out");
		root.GetProperty("parameters")[0].GetProperty("direction").GetString().Should().Be("In",
			because: "the parameters are what the command is for");
	}

	[TestCase(null)]
	[TestCase("  ")]
	[Description("A call that names no task is refused before the environment is touched.")]
	public void Execute_ShouldRefuse_WhenNoTaskIsNamed(string name) {
		// Act
		int exitCode = _sut.Execute(new GetUserTaskSignatureOptions { UserTaskName = name });

		// Assert
		exitCode.Should().Be(1, because: "there is nothing to read");
		_logger.Received(1).WriteError(GetUserTaskSignatureCommand.NameRequiredError);
		_service.ReceivedCalls().Should().BeEmpty(because: "nothing is sent for an unusable request");
	}

	[Test]
	[Description("A failed read ends with exit code 1 and its reason.")]
	public void Execute_ShouldFail_WhenTheServiceThrows() {
		// Arrange
		_service.Read(Arg.Any<string>()).Throws(new InvalidOperationException("User task 'UsrNone' was not found."));

		// Act
		int exitCode = _sut.Execute(new GetUserTaskSignatureOptions { UserTaskName = "UsrNone" });

		// Assert
		exitCode.Should().Be(1, because: "nothing was read");
		_logger.Received(1).WriteError("User task 'UsrNone' was not found.");
		_logger.DidNotReceiveWithAnyArgs().WriteInfo(default);
	}

	[Test]
	[Description("The verb needs the name of the task and reads it from --user-task-name.")]
	public void Parse_ShouldRequireTheTask_WhenTheVerbIsUsed() {
		// Act
		GetUserTaskSignatureOptions named = Parser.Default
			.ParseArguments<GetUserTaskSignatureOptions>(["--user-task-name", "UsrTask"])
			.MapResult(parsed => parsed, _ => null);
		GetUserTaskSignatureOptions unnamed = Parser.Default.ParseArguments<GetUserTaskSignatureOptions>([])
			.MapResult(parsed => parsed, _ => null);

		// Assert
		named!.UserTaskName.Should().Be("UsrTask", because: "the option carries the task");
		unnamed.Should().BeNull(because: "the option is required");
	}
}
