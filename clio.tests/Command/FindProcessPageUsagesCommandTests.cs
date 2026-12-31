using System;
using Clio.Command;
using Clio.Command.ProcessPageUsages;
using Clio.Common;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using NUnit.Framework;

namespace Clio.Tests.Command;

[TestFixture]
[Property("Module", "Command")]
public sealed class FindProcessPageUsagesCommandTests : BaseCommandTests<FindProcessPageUsagesOptions> {

	private readonly IProcessPageUsageFinder _finder = Substitute.For<IProcessPageUsageFinder>();
	private readonly ILogger _logger = Substitute.For<ILogger>();
	private FindProcessPageUsagesCommand _sut;

	protected override void AdditionalRegistrations(IServiceCollection containerBuilder) {
		base.AdditionalRegistrations(containerBuilder);
		containerBuilder.AddSingleton(_finder);
		containerBuilder.AddSingleton(_logger);
	}

	public override void Setup() {
		base.Setup();
		_sut = Container.GetRequiredService<FindProcessPageUsagesCommand>();
	}

	public override void TearDown() {
		_finder.ClearReceivedCalls();
		_logger.ClearReceivedCalls();
		base.TearDown();
	}

	[Test]
	[Description("The options reach the search, and the result is printed as JSON with exit code 0.")]
	public void Execute_ShouldPrintTheResult_WhenTheSearchSucceeds() {
		// Arrange
		ProcessPageUsageRequest request = null;
		_finder.Find(Arg.Do<ProcessPageUsageRequest>(value => request = value))
			.Returns(new ProcessPageUsageResult(true, Summary: "done", Complete: true));

		// Act
		int exitCode = _sut.Execute(new FindProcessPageUsagesOptions {
			PageNames = ["UsrPage"], ObjectNames = ["Contact"], ElementTypes = ["openEditPage"], ContinueFrom = "id",
			MaxSeconds = 30
		});

		// Assert
		exitCode.Should().Be(0, because: "the search ran");
		request.Should().BeEquivalentTo(new {
			PageNames = new[] { "UsrPage" }, ObjectNames = new[] { "Contact" }, ElementTypes = new[] { "openEditPage" },
			ContinueFrom = "id", Budget = TimeSpan.FromSeconds(30)
		}, because: "every option is passed on");
		_logger.Received(1).WriteInfo(Arg.Is<string>(text => text.Contains("\"complete\": true")));
	}

	[Test]
	[Description("Without max-seconds the search has no time limit; a value below 1 is refused before the search.")]
	public void Execute_ShouldLimitTheTimeOnlyOnRequest_WhenMaxSecondsIsSetOrNot() {
		// Arrange
		_finder.Find(Arg.Any<ProcessPageUsageRequest>()).Returns(new ProcessPageUsageResult(true));

		// Act
		int unlimited = _sut.Execute(new FindProcessPageUsagesOptions { PageNames = ["UsrPage"], ActiveOnly = true });
		int refused = _sut.Execute(new FindProcessPageUsagesOptions { PageNames = ["UsrPage"], MaxSeconds = 0 });

		// Assert
		unlimited.Should().Be(0, because: "a console call may run to the end");
		refused.Should().Be(1, because: "a limit of zero seconds is a mistake");
		_finder.Received(1).Find(Arg.Is<ProcessPageUsageRequest>(request => request.Budget == null && request.ActiveOnly));
		_logger.Received(1).WriteError(Arg.Is<string>(text => text.Contains("max-seconds")));
	}

	[Test]
	[Description("A refusal and a failed request are printed as errors with exit code 1.")]
	public void Execute_ShouldReturnOne_WhenTheSearchFails() {
		// Arrange
		_finder.Find(Arg.Any<ProcessPageUsageRequest>()).Throws(new TimeoutException("timed out"));

		// Act
		int exitCode = _sut.Execute(new FindProcessPageUsagesOptions { PageNames = ["UsrPage"] });

		// Assert
		exitCode.Should().Be(1, because: "nothing was found out");
		_logger.Received(1).WriteError("timed out");
		_logger.DidNotReceive().WriteInfo(Arg.Any<string>());
	}
}
