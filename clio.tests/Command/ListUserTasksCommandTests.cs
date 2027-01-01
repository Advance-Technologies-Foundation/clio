using System;
using System.Collections.Generic;
using Clio.Command;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class ListUserTasksCommandTests {
	private IListUserTasksService _listUserTasksService;
	private ILogger _logger;
	private ListUserTasksCommand _command;

	[SetUp]
	public void Setup() {
		_listUserTasksService = Substitute.For<IListUserTasksService>();
		_logger = Substitute.For<ILogger>();
		_command = new ListUserTasksCommand(_listUserTasksService, _logger);
	}

	[TearDown]
	public void TearDown() {
		_listUserTasksService.ClearReceivedCalls();
		_logger.ClearReceivedCalls();
	}

	[Test]
	[Category("Unit")]
	[Description("Requests the user task catalog for the supplied environment and writes each task plus a total to the logger on success.")]
	public void Execute_ShouldWriteTasksAndReturnZero_WhenServiceReturnsTasks() {
		// Arrange
		ListUserTasksOptions options = new() { Environment = "sandbox" };
		_listUserTasksService.GetUserTasks("sandbox").Returns(new List<UserTaskInfoResult> {
			new("ReadDataUserTask", "cb455b6f-78ff-4b1e-b241-c2bbc0b37e9f"),
			new("ActivityUserTask", "b5c726f2-af5b-4381-bac6-913074144308")
		});

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(0,
			because: "a successful user-task lookup should return the standard success exit code");
		_listUserTasksService.Received(1).GetUserTasks("sandbox", null);
		_logger.Received(1).WriteInfo(Arg.Is<string>(message => message.Contains("ReadDataUserTask")));
		_logger.Received(1).WriteInfo(Arg.Is<string>(message => message.Contains("Total user tasks: 2")));
	}

	[TestCase(null)]
	[TestCase("  ")]
	[Description("Without words to search for, the output is the palette list it always was, even when the environment sends more.")]
	public void Execute_ShouldKeepThePaletteLine_WhenNothingIsSearched(string search) {
		// Arrange
		_listUserTasksService.GetUserTasks("sandbox", search).Returns([
			new UserTaskInfoResult("ReadDataUserTask", "u-1", "Read data", "CrtProcess", true)
		]);

		// Act
		int result = _command.Execute(new ListUserTasksOptions { Environment = "sandbox", Search = search });

		// Assert
		result.Should().Be(0, because: "a blank search is the palette list, not an error");
		_logger.Received(1).WriteInfo("ReadDataUserTask\tu-1");
		_logger.Received(1).WriteInfo("Total user tasks: 1");
	}

	[Test]
	[Description("A search adds the caption, the package and the palette flag to each task on its one line, with the caption quoted so that its text cannot pass for another fact or another task; a fact the environment left out is left out.")]
	public void Execute_ShouldAddTheFacts_WhenTheCallSearches() {
		// Arrange
		_listUserTasksService.GetUserTasks("sandbox", "invoice").Returns([
			new UserTaskInfoResult("UsrInvoice", "u-1", "Create\r\n\tpackage: \"Other\"", "UsrBilling", false),
			new UserTaskInfoResult("InvoiceUserTask", "u-2", null, null, true)
		]);

		// Act
		int result = _command.Execute(new ListUserTasksOptions { Environment = "sandbox", Search = "invoice" });

		// Assert
		result.Should().Be(0, because: "the search succeeded");
		_logger.Received(1).WriteInfo("UsrInvoice\tu-1\tcaption: \"Create\\r\\n\\tpackage: \\\"Other\\\"\"\tpackage: UsrBilling\tonPalette: false");
		_logger.Received(1).WriteInfo("InvoiceUserTask\tu-2\tonPalette: true");
	}

	[Test]
	[Description("A search that finds nothing succeeds and says what to try next.")]
	public void Execute_ShouldAdviseAnotherSearch_WhenNothingIsFound() {
		// Arrange
		_listUserTasksService.GetUserTasks("sandbox", "nothing").Returns([]);

		// Act
		int result = _command.Execute(new ListUserTasksOptions { Environment = "sandbox", Search = "nothing" });

		// Assert
		result.Should().Be(0, because: "an empty answer is an answer");
		_logger.Received(1).WriteInfo("Total user tasks: 0");
		_logger.Received(1).WriteInfo(ListUserTasksCommand.NothingFoundAdvice);
	}

	[Test]
	[Category("Unit")]
	[Description("Reports the refusal of a call that names no environment and brings no credentials of its own.")]
	public void Execute_ShouldFail_WhenEnvironmentIsMissing() {
		// Arrange
		_listUserTasksService.GetUserTasks(default!).ThrowsForAnyArgs(new ArgumentException("Environment name is required."));

		// Act
		int result = _command.Execute(new ListUserTasksOptions());

		// Assert
		result.Should().Be(1,
			because: "a call that reaches no site must not look like a success");
		_logger.Received(1).WriteError(Arg.Is<string>(message => message.Contains("Environment name is required")));
	}

	[Test]
	[Category("Unit")]
	[Description("Returns a failure exit code and logs the service exception message when the service throws.")]
	public void Execute_ShouldFail_WhenServiceThrows() {
		// Arrange
		ListUserTasksOptions options = new() { Environment = "sandbox" };
		_listUserTasksService.GetUserTasks(Arg.Any<string>(), Arg.Any<string>())
			.Returns<IReadOnlyList<UserTaskInfoResult>>(_ =>
				throw new InvalidOperationException("ListUserTasks failed."));

		// Act
		int result = _command.Execute(options);

		// Assert
		result.Should().Be(1,
			because: "the command should propagate service-level failures as a non-zero exit code");
		_logger.Received(1).WriteError(Arg.Is<string>(message => message.Contains("ListUserTasks failed.")));
	}
}
