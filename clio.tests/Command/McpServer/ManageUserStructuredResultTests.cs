using System;
using System.Linq;
using System.Text.Json;
using Clio.Command.Administration;
using Clio.Command.McpServer.Tools;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>
/// manage-user and inspect-user answer a stable error-code and the action's answer as data beside the unchanged
/// messages, so a caller does not match clio's sentences (lane G audit item 11, row 93).
/// </summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class ManageUserStructuredResultTests {
	private static readonly Guid UserId = Guid.Parse("11111111-2222-3333-4444-555555555555");
	private static readonly Guid ContactId = Guid.Parse("66666666-7777-8888-9999-000000000000");

	private IAdministrationService _administration;
	private ILogger _logger;
	private ManageUserCommand _command;

	[SetUp]
	public void SetUp() {
		_administration = Substitute.For<IAdministrationService>();
		_logger = Substitute.For<ILogger>();
		IClioSecretFileReader secrets = Substitute.For<IClioSecretFileReader>();
		secrets.Read(Arg.Any<string>(), Arg.Any<string>()).Returns("not-a-real-password");
		_command = new ManageUserCommand(_administration, _logger, secrets);
	}

	private ManageUserOptions Create() => new() {
		Environment = "dev", Action = "create", Id = UserId, UserLogin = "tester", ContactId = ContactId,
		PasswordFile = "tester-password", Confirm = true
	};

	private static ManageUserOptions Update() => new() {
		Environment = "dev", Action = "update", Id = UserId, Active = false, Confirm = true
	};

	private static Exception Refusal(string code) => code switch {
		ManageUserErrorCodes.AlreadyExists =>
			new AdministrationConflictException("The account ID or login already exists. Inspect it and use update explicitly."),
		ManageUserErrorCodes.SiteRefused => new AdministrationRefusedException("Creatio rejected the administration operation."),
		ManageUserErrorCodes.ReadbackDiffers =>
			new AdministrationStateException("Created account readback differs from the request. Inspect before retrying."),
		ManageUserErrorCodes.Argument => new ArgumentException("The contact ID must identify one existing contact."),
		_ => new TimeoutException("transport detail")
	};

	[TestCase(ManageUserErrorCodes.AlreadyExists)]
	[TestCase(ManageUserErrorCodes.SiteRefused)]
	[TestCase(ManageUserErrorCodes.ReadbackDiffers)]
	[TestCase(ManageUserErrorCodes.Argument)]
	[TestCase(ManageUserErrorCodes.Failed)]
	[Description("A refused create answers its stable code; the logged message is the one clio wrote before (the site's text never).")]
	public void Execute_Should_Record_The_Code_Of_A_Refused_Create(string code) {
		// Arrange
		Exception refusal = Refusal(code);
		_administration.CreateUser(default, default, default, default, default, default).ReturnsForAnyArgs(_ => throw refusal);

		// Act
		int exitCode = _command.Execute(Create());

		// Assert
		exitCode.Should().Be(1, because: "the create was refused");
		_command.ErrorCode.Should().Be(code, because: "each refusal class has its own stable code");
		_command.Result.Should().BeNull(because: "a refusal has no answer");
		string expectedMessage = code is ManageUserErrorCodes.SiteRefused or ManageUserErrorCodes.Failed
			? "The user operation failed. Check permissions and inspect the account before retrying; partial changes may exist."
			: refusal.Message;
		_logger.Received(1).WriteError(expectedMessage);
	}

	[Test]
	[Description("A successful action records its answer as data, the same JSON it logs, and clears an earlier code.")]
	public void Execute_Should_Record_The_Answer_On_Success() {
		// Arrange
		JsonElement account = JsonSerializer.SerializeToElement(new { Id = UserId, Name = "tester", Active = false });
		_administration.UpdateUser(UserId, null, null, false).Returns(account);
		_administration.CreateUser(default, default, default, default, default, default)
			.ReturnsForAnyArgs(_ => throw new AdministrationConflictException("exists"));
		_command.Execute(Create());

		// Act
		int exitCode = _command.Execute(Update());

		// Assert
		exitCode.Should().Be(0, because: "the update succeeded");
		_command.ErrorCode.Should().BeNull(because: "a success clears the code of the earlier call");
		_command.Result!.Value.GetProperty("Name").GetString().Should().Be("tester", because: "the answer is the account");
		_logger.Received(1).WriteInfo(JsonSerializer.Serialize(account));
	}

	[TestCase(0, null, null)]
	[TestCase(78, ManageUserErrorCodes.AlreadyExists, ManageUserErrorCodes.Version)]
	[TestCase(1, ManageUserErrorCodes.SiteRefused, ManageUserErrorCodes.SiteRefused)]
	[TestCase(1, null, ManageUserErrorCodes.Failed)]
	[Description("The tool answer takes the command's code; exit 78 (the version gate, before the command runs) is version; a failure with no code is failed.")]
	public void From_Should_Map_The_Exit_Code_And_The_Commands_Code(int exitCode, string commandCode, string expected) {
		// Arrange
		if (commandCode is not null) {
			_administration.CreateUser(default, default, default, default, default, default)
				.ReturnsForAnyArgs(_ => throw Refusal(commandCode));
			_command.Execute(Create());
		}
		CommandExecutionResult result = new(exitCode, []);

		// Act
		ManageUserExecutionResult answer = ManageUserExecutionResult.From(result, commandCode is null ? null : _command);

		// Assert
		answer.ErrorCode.Should().Be(expected, because: "the code follows the exit code and the command's classification");
	}

	[Test]
	[Description("inspect-user refuses a mutation action with error-code argument, and the wire name is error-code.")]
	public void Inspect_Should_Answer_Argument_For_A_Mutation_Action() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		ManageUserTool tool = new(_command, _logger, resolver);

		// Act
		ManageUserExecutionResult answer = tool.Inspect(new ManageUserArgs { EnvironmentName = "dev", Action = "delete", Id = UserId });
		using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(answer));

		// Assert
		answer.ExitCode.Should().Be(1, because: "inspect-user does not mutate");
		json.RootElement.GetProperty("error-code").GetString().Should().Be(ManageUserErrorCodes.Argument,
			because: "the refusal is an argument refusal, by its kebab-case wire name");
		resolver.ReceivedCalls().Should().BeEmpty(because: "nothing reaches an environment");
	}
}
