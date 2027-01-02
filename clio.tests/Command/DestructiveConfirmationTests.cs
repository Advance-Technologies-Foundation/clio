using System.Collections.Generic;
using Clio.Command;
using Clio.Common;
using FluentAssertions;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Command;

/// <summary>Pins the decisions and the exact output of the gate the destructive commands share.</summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "Command")]
public sealed class DestructiveConfirmationTests {

	private const string Summary = "Grant 'read' to X.";
	private IInteractiveConsole _console;
	private ILogger _logger;
	private List<string> _output;

	[SetUp]
	public void SetUp() {
		_console = Substitute.For<IInteractiveConsole>();
		_logger = Substitute.For<ILogger>();
		_output = [];
		_logger.When(l => l.WriteError(Arg.Any<string>())).Do(call => _output.Add("E " + call.Arg<string>()));
		_logger.When(l => l.WriteWarning(Arg.Any<string>())).Do(call => _output.Add("W " + call.Arg<string>()));
		_logger.When(l => l.WriteInfo(Arg.Any<string>())).Do(call => _output.Add("I " + call.Arg<string>()));
	}

	[Test]
	[Description("--confirm approves the change without a prompt and without any output.")]
	public void Confirm_ShouldApproveSilently_WhenConfirmFlagIsSet() {
		// Arrange
		_console.IsInteractive.Returns(true);

		// Act
		ConfirmDecision decision = DestructiveConfirmation.Confirm(true, _console, _logger, Request());

		// Assert
		decision.Should().Be(ConfirmDecision.Approved, because: "--confirm is the approval");
		_output.Should().BeEmpty(because: "nothing is left to ask or to say");
		_console.DidNotReceiveWithAnyArgs().Prompt(default);
	}

	[TestCase(true, " (or --preview to see it first)")]
	[TestCase(false, "")]
	[Description("A non-interactive run without --confirm is refused; --preview is suggested only when the command has it.")]
	public void Confirm_ShouldRefuseWithoutPrompting_WhenNonInteractive(bool hasPreview, string previewHint) {
		// Arrange
		_console.IsInteractive.Returns(false);

		// Act
		ConfirmDecision decision = DestructiveConfirmation.Confirm(false, _console, _logger, Request(hasPreview));

		// Assert
		decision.Should().Be(ConfirmDecision.Refused, because: "a destructive change is never applied silently");
		_output.Should().Equal([
			"E Error: set-x is destructive and needs confirmation. Re-run with --confirm to apply the change"
			+ $"{previewHint}: {Summary}"
		], because: "the refusal is the only output and its text is a contract");
		_console.DidNotReceiveWithAnyArgs().Prompt(default);
	}

	[Test]
	[Description("An interactive yes approves the change after the summary and the facts are shown.")]
	public void Confirm_ShouldApprove_WhenUserAnswersYes() {
		// Arrange
		_console.IsInteractive.Returns(true);
		Answers(true);

		// Act
		ConfirmDecision decision = DestructiveConfirmation.Confirm(false, _console, _logger, Request());

		// Assert
		decision.Should().Be(ConfirmDecision.Approved, because: "the user said yes");
		_output.Should().Equal([$"W About to change x permissions: {Summary}", "W   fact 1", "W   fact 2", "P Apply this change?"],
			because: "the user must see what is approved before the question");
	}

	[Test]
	[Description("An interactive no cancels the change and says so.")]
	public void Confirm_ShouldCancel_WhenUserAnswersNo() {
		// Arrange
		_console.IsInteractive.Returns(true);
		Answers(false);

		// Act
		ConfirmDecision decision = DestructiveConfirmation.Confirm(false, _console, _logger, Request());

		// Assert
		decision.Should().Be(ConfirmDecision.Cancelled, because: "the user said no");
		_output.Should().Equal(
			[$"W About to change x permissions: {Summary}", "W   fact 1", "W   fact 2", "P Apply this change?",
				"I X change cancelled."],
			because: "the cancellation is reported after the plan");
	}

	private void Answers(bool answer) =>
		_console.Prompt(Arg.Any<string>()).Returns(call => {
			_output.Add("P " + call.Arg<string>());
			return answer;
		});

	private static ConfirmRequest Request(bool hasPreview = true) =>
		new("set-x", "change x permissions", Summary, ["fact 1", "fact 2"], "X change cancelled.", hasPreview);
}
