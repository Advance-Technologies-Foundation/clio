using System;
using Clio.Common;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NUnit.Framework;

namespace Clio.Tests.Common;

[TestFixture]
[Category("Unit")]
[Property("Module", "Common")]
public sealed class LineInteractiveConsoleTests {

	[Test]
	[Description("With redirected input the prompt declines without writing the question or reading an answer.")]
	public void Prompt_ShouldDeclineWithoutReading_WhenInputIsRedirected() {
		// Arrange
		ILogger logger = Substitute.For<ILogger>();
		bool read = false;
		LineInteractiveConsole sut = new(logger, () => true, () => {
			read = true;
			return "y";
		});

		// Act
		bool approved = sut.Prompt("Apply this change?");

		// Assert
		approved.Should().BeFalse(because: "a host nobody can answer on must fail closed");
		read.Should().BeFalse(because: "reading redirected input would consume the MCP protocol stream or block");
		logger.DidNotReceiveWithAnyArgs().WriteInfo(default);
	}

	[Test]
	[Description("Forcing the non-interactive console into a container leaves the line console of set-record-rights in place.")]
	public void Resolve_ShouldKeepLineConsole_WhenNonInteractiveConsoleIsForced() {
		// Arrange
		EnvironmentSettings settings = new() { Uri = "http://localhost", Login = "x", Password = "x" };
		IServiceProvider container = new BindingsModule().Register(settings, NonInteractiveConsole.ForceInContainer);

		// Act
		ILineInteractiveConsole line = container.GetRequiredService<ILineInteractiveConsole>();
		IInteractiveConsole console = container.GetRequiredService<IInteractiveConsole>();

		// Assert
		line.Should().BeOfType<LineInteractiveConsole>(
			because: "a set-record-rights scenario step without --confirm still asks on a terminal");
		console.Should().BeSameAs(NonInteractiveConsole.Shared,
			because: "the line console must not take the place of the forced one");
	}
}
