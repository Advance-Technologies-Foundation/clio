using System;
using System.Threading;
using System.Threading.Tasks;
using Clio.Command;
using Clio.Command.McpServer;
using Clio.Command.McpServer.Tools;
using Clio.Command.RuntimeVerification;
using Clio.Common;
using Clio.Common.BrowserSession;
using FluentAssertions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command.McpServer;

/// <summary>A mode lookup that throws ends page-smoke before a browser is resolved, so no page is opened on a guessed mode.</summary>
[TestFixture]
[Category("Unit")]
[Property("Module", "McpServer")]
public sealed class PageSmokeToolModeFailureTests {

	private const string BrowserExecutable = "/opt/chrome";

	[Test]
	[Description("When the mode lookup throws, page-smoke reports failure and resolves no browser, so no page is opened on a guessed mode.")]
	public async Task Run_Should_Fail_Without_Resolving_A_Browser_When_The_Mode_Lookup_Throws() {
		// Arrange
		IToolCommandResolver resolver = Substitute.For<IToolCommandResolver>();
		IPageSmokeRunner runner = Substitute.For<IPageSmokeRunner>();
		resolver.Resolve<IPageSmokeRunner>(Arg.Any<EnvironmentOptions>()).Returns(runner);
		IPageSmokeModeResolver modes = Substitute.For<IPageSmokeModeResolver>();
		modes.Resolve(Arg.Any<string>()).Throws(new InvalidOperationException("the mode lookup exploded"));
		resolver.Resolve<IPageSmokeModeResolver>(Arg.Any<EnvironmentOptions>()).Returns(modes);
		IPageSmokeBrowserResolver browser = Substitute.For<IPageSmokeBrowserResolver>();
		browser.ResolveAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
			.Returns(new PageSmokeBrowserResolution(BrowserExecutable, null, null, null));
		PageSmokeTool tool = new(resolver, new OperationCorrelationIdProvider(), browser);

		// Act
		PageSmokeResponse response = await tool.Run(new PageSmokeArgs {
			EnvironmentName = "dev",
			Page = "UsrOrders_FormPage"
		});

		// Assert
		response.Success.Should().BeFalse(because: "a mode that cannot be read must not open the page");
		_ = browser.DidNotReceiveWithAnyArgs().ResolveAsync(default(string), default(string), default(CancellationToken));
		_ = runner.DidNotReceiveWithAnyArgs().RunAsync(default(PageSmokeRequest), default(CancellationToken));
	}
}
